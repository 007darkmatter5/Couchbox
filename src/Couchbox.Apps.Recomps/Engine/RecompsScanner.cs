using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>One recomp found in the recomps folder. <paramref name="Folder"/> and <paramref name="Program"/> are full paths and stay in memory (never logged).</summary>
public sealed record RecompGame(string Id, string Title, string Folder, string ProgramRelative, string FolderName, string? CatalogId = null, string? CoverUrl = null, string? Origin = null)
{
    public const string SystemId = "recomps";
    public const string EngineId = "recomps";

    /// <summary>The filter chip this recomp is under: its original console when the catalog knows it, else "Other".</summary>
    public string Group => Origin is { Length: > 0 } o ? o.ToLowerInvariant() : OtherGroup;

    public const string OtherGroup = "other";

    public string Program => Path.Combine(Folder, ProgramRelative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The id this recomp is registered under in RecompLauncher's library: the catalog's id when the catalog knows it (so RecompLauncher shows its box art), else <see cref="Id"/>.</summary>
    public string LibraryId => CatalogId is { Length: > 0 } c ? c : Id;

    /// <summary>
    /// The entry the shared game session starts. Core carries the game's folder, ArtName its own id (<c>own-...</c>: it names the run copy on this box, so saves
    /// stay where 1.2 left them) and InnerName the id RecompLauncher knows it by (the engine reads all three).
    /// </summary>
    public GameEntry ToEntry() => new(Title, SystemId, "Recomp", Folder, Program, InnerName: LibraryId, ArtName: Id, Engine: EngineId);
}

public enum RecompsScanState
{
    Found,
    NoFolder,
    ChooseFolder,
    FolderMissing,
    Offline,
    Empty,
}

public sealed record RecompsScanResult(RecompsScanState State, IReadOnlyList<RecompGame> Games);

/// <summary>
/// Finds the recomps in a folder: each folder inside it that holds a native Linux program is one recomp (a lone .AppImage in the folder is one too).
/// Windows-only folders are skipped (no Proton). The program is named by the folder's recomplauncher.json when it has one, else it is the program
/// whose name fits the folder, else the only one. Hidden folders and links are never followed. Reads headers only; it never writes.
/// </summary>
public static class RecompsScanner
{
    public const int MaxGames = 500;
    public const int MaxLook = 400;
    public const string ManifestName = "recomplauncher.json";

    private static readonly string[] SkipWords = ["uninstall", "crashpad", "crashhandler", "updater", "setup", "installer", "unins", "dxsetup"];
    private static readonly string[] NotPrograms = [".so", ".dll", ".exe", ".json", ".txt", ".md", ".png", ".jpg", ".jpeg", ".webp", ".ini", ".cfg", ".dat", ".pak", ".bin", ".zip", ".xml", ".yml", ".yaml", ".toml", ".sha256", ".log"];

    public static IReadOnlyList<RecompGame> Scan(string root, CancellationToken ct = default)
    {
        var games = new List<RecompGame>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var rootInfo = new DirectoryInfo(root);
        foreach (var dir in SafeDirs(rootInfo).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (games.Count >= MaxGames)
            {
                break;
            }

            if (FindProgram(dir) is { } program)
            {
                games.Add(Make(dir.FullName, dir.Name, program, used));
            }
        }

        // A lone AppImage kept directly in the folder is a recomp of its own.
        foreach (var file in SafeFiles(rootInfo).Where(f => f.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (games.Count < MaxGames)
            {
                games.Add(Make(root, Path.GetFileNameWithoutExtension(file.Name), file.Name, used));
            }
        }

        return games.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static RecompGame Make(string folder, string folderName, string programRelative, HashSet<string> used)
    {
        var slug = Slug(folderName);
        var id = "own-" + slug;
        if (!used.Add(id))
        {
            id += "-" + Hash(folder + "/" + programRelative);
            used.Add(id);
        }

        return new RecompGame(id, CleanTitle(folderName), folder, programRelative, folderName);
    }

    /// <summary>The program of a recomp folder (path relative to it, '/'-separated), or null when there is no native Linux program in it.</summary>
    public static string? FindProgram(DirectoryInfo dir)
    {
        if (NamedByManifest(dir) is { } named)
        {
            return named;
        }

        var found = new List<(string Relative, int Depth)>();
        foreach (var file in SafeFiles(dir))
        {
            AddIfProgram(file, file.Name, 0, found);
        }

        foreach (var sub in SafeDirs(dir).Take(12))
        {
            foreach (var file in SafeFiles(sub))
            {
                AddIfProgram(file, sub.Name + "/" + file.Name, 1, found);
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        var folderKey = Normalize(dir.Name);
        return found
            .OrderByDescending(f => Normalize(Path.GetFileNameWithoutExtension(f.Relative)) == folderKey ? 3 : Normalize(Path.GetFileNameWithoutExtension(f.Relative)).Contains(folderKey, StringComparison.Ordinal) ? 2 : 0)
            .ThenBy(f => f.Depth)
            .ThenBy(f => f.Relative.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f.Relative, StringComparer.OrdinalIgnoreCase)
            .First().Relative;
    }

    // recomplauncher.json's start.program, when it names a real file inside the folder.
    private static string? NamedByManifest(DirectoryInfo dir)
    {
        try
        {
            var manifest = Path.Combine(dir.FullName, ManifestName);
            var info = new FileInfo(manifest);
            if (!info.Exists || info.Length > 256 * 1024 || info.LinkTarget is not null)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object
                && start.TryGetProperty("program", out var program) && program.ValueKind == JsonValueKind.Array
                && program.GetArrayLength() > 0 && program[0].ValueKind == JsonValueKind.String
                && program[0].GetString() is { Length: > 0 } relative
                && RomsPath.IsSafeRelative(relative) && !relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(dir.FullName, relative)) && new FileInfo(Path.Combine(dir.FullName, relative)).LinkTarget is null)
            {
                return relative;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Not usable: look for a program the plain way.
        }

        return null;
    }

    private static void AddIfProgram(FileInfo file, string relative, int depth, List<(string, int)> found)
    {
        if (found.Count >= MaxLook || file.LinkTarget is not null || file.Name.StartsWith('.'))
        {
            return;
        }

        var lower = file.Name.ToLowerInvariant();
        if (SkipWords.Any(lower.Contains) || (NotPrograms.Any(lower.EndsWith) && !lower.EndsWith(".bin", StringComparison.Ordinal)))
        {
            return;
        }

        if (lower.EndsWith(".appimage", StringComparison.Ordinal) || lower.EndsWith(".sh", StringComparison.Ordinal) || IsElf(file))
        {
            found.Add((relative, depth));
        }
    }

    /// <summary>True when the file starts with the ELF magic (a native Linux program). Its mode is not used: a network share can show every file as runnable.</summary>
    public static bool IsElf(FileInfo file)
    {
        try
        {
            if (file.Length < 64)
            {
                return false;
            }

            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4 && magic[0] == 0x7F && magic[1] == (byte)'E' && magic[2] == (byte)'L' && magic[3] == (byte)'F'
                && !file.Name.Contains(".so", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IEnumerable<DirectoryInfo> SafeDirs(DirectoryInfo dir)
    {
        try
        {
            return dir.EnumerateDirectories().Where(d => !d.Name.StartsWith('.') && d.LinkTarget is null).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<FileInfo> SafeFiles(DirectoryInfo dir)
    {
        try
        {
            return dir.EnumerateFiles().Take(MaxLook).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Lower-case letters and digits only: what two names are compared by.</summary>
    public static string Normalize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    /// <summary>A name for a folder that is not in the catalog: underscores and dots become spaces, tags in brackets go, spacing is tidied.</summary>
    public static string CleanTitle(string folderName)
    {
        var sb = new StringBuilder();
        var depth = 0;
        foreach (var c in folderName)
        {
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                sb.Append(c is '_' ? ' ' : c);
            }
        }

        var text = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? folderName : text;
    }

    private static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }

        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "game" : slug.Length > 48 ? slug[..48].TrimEnd('-') : slug;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..6].ToLowerInvariant();
}
