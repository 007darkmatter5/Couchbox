namespace Couchbox.Games;

/// <summary>One playable system, loaded from config/games/systems.toml.</summary>
public sealed record GameSystem(
    string Id,
    string Name,
    string Core,
    string Tier,
    IReadOnlyList<string> Extensions,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> BiosFiles,
    bool BiosOptional,
    string Thumbnails = "")
{
    public bool BiosRequired => BiosFiles.Count > 0 && !BiosOptional;
}

public sealed class SystemCatalog
{
    private readonly Dictionary<string, GameSystem> _byId;
    private readonly Dictionary<string, GameSystem> _byAlias;

    private SystemCatalog(IReadOnlyList<GameSystem> systems)
    {
        Systems = systems;
        _byId = systems.ToDictionary(system => system.Id, StringComparer.OrdinalIgnoreCase);
        _byAlias = new Dictionary<string, GameSystem>(StringComparer.Ordinal);
        foreach (var system in systems)
        {
            Remember(system.Id, system);
            foreach (var alias in system.Aliases)
            {
                Remember(alias, system);
            }
        }
    }

    public IReadOnlyList<GameSystem> Systems { get; }

    public static SystemCatalog Load(string path) => Parse(File.ReadAllText(path));

    public static SystemCatalog Parse(string text)
    {
        var sections = Toml.Parse(text);
        var systems = new List<GameSystem>();
        foreach (var (id, keys) in sections)
        {
            if (id == "_")
            {
                continue;
            }

            var bios = Value(keys, "bios");
            var optional = bios.StartsWith("optional", StringComparison.OrdinalIgnoreCase);
            var biosText = optional ? bios["optional".Length..].Trim() : bios;
            systems.Add(new GameSystem(
                id,
                Value(keys, "name").Length == 0 ? id : Value(keys, "name"),
                Value(keys, "core"),
                Value(keys, "tier").Length == 0 ? "1" : Value(keys, "tier"),
                Split(Value(keys, "extensions")),
                Split(Value(keys, "aliases")),
                Split(biosText),
                optional,
                Value(keys, "thumbnails")));
        }

        return new SystemCatalog(systems);
    }

    public GameSystem? ById(string id) =>
        _byId.TryGetValue(id, out var system) ? system : null;

    /// <summary>
    /// Folder names match the id or an alias. Matching ignores case and
    /// punctuation, and also accepts the words before " - ".
    /// </summary>
    public GameSystem? MatchFolder(string folderName)
    {
        if (TryAlias(folderName, out var system))
        {
            return system;
        }

        var dash = folderName.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && TryAlias(folderName[..dash], out system))
        {
            return system;
        }

        return null;
    }

    private bool TryAlias(string text, out GameSystem system)
    {
        var key = Normalize(text);
        if (key.Length > 0 && _byAlias.TryGetValue(key, out system!))
        {
            return true;
        }

        system = null!;
        return false;
    }

    private void Remember(string alias, GameSystem system)
    {
        var key = Normalize(alias);
        if (key.Length > 0 && !_byAlias.ContainsKey(key))
        {
            _byAlias[key] = system;
        }
    }

    internal static string Normalize(string text)
    {
        var buffer = new char[text.Length];
        var length = 0;
        var space = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buffer[length++] = char.ToLowerInvariant(ch);
                space = false;
                continue;
            }

            if (length > 0 && !space)
            {
                buffer[length++] = ' ';
                space = true;
            }
        }

        if (length > 0 && buffer[length - 1] == ' ')
        {
            length--;
        }

        return new string(buffer, 0, length);
    }

    private static string Value(Dictionary<string, string> keys, string name) =>
        keys.TryGetValue(name, out var value) ? value : "";

    private static string[] Split(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 0)
            .ToArray();
}
