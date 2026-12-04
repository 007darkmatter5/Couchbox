using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

public sealed record CatalogFlatpak(string? Ref, string? AppId, string? Remote, string? Commit, string? Version);

public sealed record CatalogCore(string? Name, string? Sha256);

public sealed record CatalogCores(string? Url, long Size, string? Sha256, string? Prefix, List<CatalogCore>? Files);

public sealed record GameSystem(string Id, string Name, List<string> Extensions, string Core);

public sealed record CatalogApp(
    string? Id,
    string? Name,
    string? Short,
    string? Kind,
    List<string>? Architectures,
    string? Size,
    string? Download,
    long NeedBytes,
    string? Note,
    CatalogFlatpak? Flatpak,
    CatalogCores? Cores,
    List<GameSystem>? Systems)
{
    public bool SupportsArch(string arch) => Architectures?.Contains(arch) == true;

    public IReadOnlyList<GameSystem> GameSystems => Systems ?? [];
}

/// <summary>
/// The built-in list of things the Store can install. It ships in the image, so it is as trusted as
/// the image: no refresh from the network and no signature. Unknown fields are ignored, and an entry of a kind
/// this version does not know (or one that is missing something it needs) is simply not shown.
/// </summary>
public sealed class Catalog
{
    private sealed record Doc(int Version, List<CatalogApp>? Apps);

    public const int KnownVersion = 1;
    public const string FlatpakKind = "flatpak";

    private static readonly Regex Id = new("^[a-z0-9][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);
    private static readonly Regex Ref = new(@"^app/[A-Za-z0-9._-]+/[A-Za-z0-9_]+/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex CoreFile = new(@"^[A-Za-z0-9._-]+_libretro\.so$", RegexOptions.CultureInvariant);

    public static Catalog Empty { get; } = new([]);

    public Catalog(IReadOnlyList<CatalogApp> apps) => Apps = apps;

    /// <summary>The entries this version can show and install.</summary>
    public IReadOnlyList<CatalogApp> Apps { get; }

    public CatalogApp? Find(string? id) => id is null ? null : Apps.FirstOrDefault(a => a.Id == id);

    public static string CurrentArch() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "aarch64",
        var other => other.ToString().ToLowerInvariant(),
    };

    public static Catalog Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public static Catalog Parse(string json)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Doc>(json, AppsJson.Options);
            if (doc is null || doc.Version != KnownVersion)
            {
                return Empty;
            }

            var apps = new List<CatalogApp>();
            foreach (var app in doc.Apps ?? [])
            {
                if (app is not null && Usable(app) && apps.All(a => a.Id != app.Id))
                {
                    apps.Add(app);
                }
            }

            return new Catalog(apps);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static bool Usable(CatalogApp a)
    {
        if (a.Kind != FlatpakKind || a.Id is null || !Id.IsMatch(a.Id)
            || string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Short)
            || a.Architectures is not { Count: > 0 })
        {
            return false;
        }

        var f = a.Flatpak;
        var c = a.Cores;
        if (f is null || f.Ref is null || !Ref.IsMatch(f.Ref) || string.IsNullOrEmpty(f.AppId)
            || !f.Ref.StartsWith("app/" + f.AppId + "/", StringComparison.Ordinal)
            || string.IsNullOrEmpty(f.Remote) || f.Commit is null || !Hex64.IsMatch(f.Commit))
        {
            return false;
        }

        if (c is null || c.Url is null || !c.Url.StartsWith("https://", StringComparison.Ordinal) || c.Size <= 0
            || c.Sha256 is null || !Hex64.IsMatch(c.Sha256) || string.IsNullOrEmpty(c.Prefix)
            || c.Files is not { Count: > 0 })
        {
            return false;
        }

        if (c.Files.Any(x => x is null || x.Name is null || !CoreFile.IsMatch(x.Name) || x.Sha256 is null || !Hex64.IsMatch(x.Sha256)))
        {
            return false;
        }

        // Every system names a core that is one of the files, and at least one extension.
        return a.GameSystems.All(s => s is not null && c.Files.Any(x => x.Name == s.Core) && s.Extensions is { Count: > 0 });
    }
}
