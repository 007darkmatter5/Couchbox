using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// A flatpak runtime extension an app wants installed next to it, pinned to a tested commit (Plex: the Intel VA-API driver for
/// Quick Sync). The ref is "runtime/&lt;id&gt;/&lt;arch&gt;/&lt;branch&gt;".
/// </summary>
public sealed record CatalogExtension(string? Ref, string? Commit);

/// <summary>The flatpak block of an app. <paramref name="Extensions"/> is optional: a reader that does not know it ignores it.</summary>
public sealed record CatalogFlatpak(string? Ref, string? AppId, string? Remote, string? Commit, string? Version, List<CatalogExtension>? Extensions = null)
{
    public IReadOnlyList<CatalogExtension> ExtensionList => Extensions ?? [];
}

public sealed record CatalogCore(string? Name, string? Sha256);

public sealed record CatalogCores(string? Url, long Size, string? Sha256, string? Prefix, List<CatalogCore>? Files);

/// <summary>
/// One system Retro Games plays. <paramref name="FallbackCore"/> (0.6.46, Nintendo 64) is the core used instead of <paramref name="Core"/> for a game
/// on the known-problem list and wherever the main core can't run on this box (see <see cref="N64Cores"/>); null for a system with one core.
/// </summary>
public sealed record GameSystem(string Id, string Name, List<string> Extensions, string Core, string? FallbackCore = null, string? Engine = null);

/// <summary>
/// The Games app's arcade core, kept apart from "systems" so a list that names it still reads on older versions (they
/// ignore the unknown field). Arcade is not a cartridge system: it has no extension list (so no file name ever picks it) and no game list.
/// </summary>
public sealed record CatalogArcade(string? Id, string? Name, string? Core);

/// <summary>
/// Reads the "arcade" object leniently: anything that is not an object (or a field of the wrong kind) is just not there, so
/// a bad arcade entry can never make the whole list unreadable. Unknown fields are ignored.
/// </summary>
public sealed class CatalogArcadeConverter : System.Text.Json.Serialization.JsonConverter<CatalogArcade?>
{
    public override CatalogArcade? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var e = doc.RootElement;
        if (e.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new CatalogArcade(Text("id"), Text("name"), Text("core"));
    }

    public override void Write(Utf8JsonWriter writer, CatalogArcade? value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("id", value?.Id);
        writer.WriteString("name", value?.Name);
        writer.WriteString("core", value?.Core);
        writer.WriteEndObject();
    }
}

/// <summary>
/// Optional tile art hints of an app (0.6.41): an accent colour ("#rrggbb") and the name of one of the generic icons in
/// <see cref="TileArtResolver.IconNames"/>. A hint that is missing or invalid is just not used (the app is still listed).
/// </summary>
public sealed record CatalogTile(string? Accent, string? Icon);

/// <summary>Reads the "tile" object leniently, like <see cref="CatalogArcadeConverter"/>: anything else is just not there.</summary>
public sealed class CatalogTileConverter : System.Text.Json.Serialization.JsonConverter<CatalogTile?>
{
    public override CatalogTile? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var e = doc.RootElement;
        if (e.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new CatalogTile(Text("accent"), Text("icon"));
    }

    public override void Write(Utf8JsonWriter writer, CatalogTile? value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("accent", value?.Accent);
        writer.WriteString("icon", value?.Icon);
        writer.WriteEndObject();
    }
}

/// <summary>
/// The app piece (the screens) of an app, as the list names it (0.6.47): its own version, the shared app API number it needs
/// (<paramref name="Compat"/>), the Couchbox it was tested with and, only if the list can carry it, the first Couchbox that
/// has the API it needs (<paramref name="NeedsCouchbox"/>), and where to get it. A package without a url is only a statement
/// of what the image carries (nothing to download). <paramref name="Notes"/> is the app's What's new (plain lines).
/// </summary>
public sealed record CatalogPackage(
    string? Version,
    int Compat,
    string? TestedWith,
    string? NeedsCouchbox,
    string? Url,
    long Size,
    string? Sha256,
    List<string>? Notes)
{
    public bool Downloadable => Url is not null && Sha256 is not null && Size > 0;

    public IReadOnlyList<string> NoteList => Notes ?? [];
}

/// <summary>Reads the "package" object leniently, like <see cref="CatalogTileConverter"/>: anything else is just not there.</summary>
public sealed class CatalogPackageConverter : System.Text.Json.Serialization.JsonConverter<CatalogPackage?>
{
    public override CatalogPackage? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var e = doc.RootElement;
        if (e.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        long Number(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
        List<string>? notes = null;
        if (e.TryGetProperty("notes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            notes = list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        }

        return new CatalogPackage(Text("version"), (int)Math.Clamp(Number("compat"), 0, int.MaxValue), Text("testedWith"), Text("needsCouchbox"), Text("url"), Number("size"), Text("sha256"), notes);
    }

    public override void Write(Utf8JsonWriter writer, CatalogPackage? value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("version", value?.Version);
        writer.WriteNumber("compat", value?.Compat ?? 0);
        writer.WriteString("testedWith", value?.TestedWith);
        writer.WriteString("needsCouchbox", value?.NeedsCouchbox);
        writer.WriteString("url", value?.Url);
        writer.WriteNumber("size", value?.Size ?? 0);
        writer.WriteString("sha256", value?.Sha256);
        writer.WriteEndObject();
    }
}

public sealed record SystemFile(string? Name, string? Sha256, bool Executable);

public sealed record SystemPayload(string? Arch, string? Url, long Size, string? Sha256, string? Prefix, List<SystemFile>? Files);

public sealed record SystemService(string? Exec, List<string>? Args);

public sealed record CatalogSystem(string? Version, List<SystemPayload>? Payloads, SystemService? Service)
{
    public SystemPayload? PayloadFor(string arch) => Payloads?.FirstOrDefault(p => p.Arch == arch);
}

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
    List<GameSystem>? Systems,
    CatalogSystem? System = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(CatalogArcadeConverter))] CatalogArcade? Arcade = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(CatalogTileConverter))] CatalogTile? Tile = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(CatalogPackageConverter))] CatalogPackage? Package = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(CatalogPackageConverter))] CatalogPackage? Beta = null,
    string? Channel = null)
{
    /// <summary>An app that only exists as a beta (it came from the list's "betaApps"): hidden from the Store unless "Include beta apps" is on.</summary>
    public bool IsBetaOnly => Channel == Catalog.BetaChannel;

    /// <summary>This app as its beta build: the same entry with the beta piece where the stable one was.</summary>
    public CatalogApp AsBetaBuild() => Beta is null ? this : this with { Package = Beta };

    public bool IsSystem => Kind == Catalog.SystemKind;

    /// <summary>An app that is only its piece plus a program the piece names (see <see cref="Catalog.PieceKind"/>).</summary>
    public bool IsPiece => Kind == Catalog.PieceKind;

    /// <summary>The arcade "system" for the Games page (Arcade chip, tiles), or null when the list has none or it is not valid.</summary>
    public GameSystem? ArcadeSystem =>
        Arcade is { Id: Catalog.ArcadeId, Name: { Length: > 0 } name, Core: { Length: > 0 } core } ? new GameSystem(Catalog.ArcadeId, name, [], core) : null;

    public bool SupportsArch(string arch) =>
        Architectures?.Contains(arch) == true && (!IsSystem || System?.PayloadFor(arch) is not null);

    public IReadOnlyList<GameSystem> GameSystems => Systems ?? [];
}

/// <summary>
/// A list of things the Store can install: the one built into the image, or a newer one from the signed online
/// feed (see <see cref="StoreFeed"/>; the signature is checked before a list gets here). Unknown fields are
/// ignored, and an entry of a kind this version does not know (or one that is missing something it needs, or has
/// a plain-http download) is simply not shown.
/// </summary>
public sealed class Catalog
{
    private sealed record Doc(int Version, long? Serial, List<CatalogApp>? Apps, List<CatalogApp>? BetaApps = null);

    public const int KnownVersion = 1;
    public const string FlatpakKind = "flatpak";
    public const string SystemKind = "system";

    /// <summary>
    /// The beta channel (0.6.66). Beta things live INSIDE the same signed list, where a 0.6.65 or older Couchbox never looks: beta-only apps are in
    /// the top-level "betaApps" array (an unknown field, ignored by older versions) and a beta build of an existing app is the optional "beta"
    /// object on that app (also an unknown field, ignored). The stable "apps" entries and their "package" are never changed by it.
    /// </summary>
    public const string BetaChannel = "beta";

    /// <summary>
    /// An app that is only its piece (0.6.55): no flatpak of its own. What it needs on the box (a program, as a payload) is named by the piece's
    /// app.json "emulators", and the helper installs that with the piece. Recomps is the first (x86_64 only, for its program); Weather (managed code only) is for PCs and Pis.
    /// </summary>
    public const string PieceKind = "piece";
    public const string ArcadeId = "arcade";

    /// <summary>The one flatpak app that needs a "cores" block (Retro Games). Same as <see cref="AppsCore.GamesId"/>.</summary>
    private const string GamesAppId = "games";

    /// <summary>The most extensions one app may list.</summary>
    public const int MaxExtensions = 4;

    private static readonly Regex Id = new("^[a-z0-9][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);
    private static readonly Regex Ref = new(@"^app/[A-Za-z0-9._-]+/[A-Za-z0-9_]+/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex ExtensionRef = new(@"^runtime/[A-Za-z0-9._-]+/([A-Za-z0-9_]+)/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex SystemVersion = new(@"^[0-9][0-9A-Za-z.+_-]{0,31}$", RegexOptions.CultureInvariant);
    private static readonly Regex SystemName = new(@"^[A-Za-z0-9._/-]{1,200}$", RegexOptions.CultureInvariant);
    private static readonly Regex ArgChars = new(@"^[A-Za-z0-9._,:=/@+-]{1,200}$", RegexOptions.CultureInvariant);
    private static readonly string[] Placeholders = ["{state}", "{run}", "{app}"];
    private static readonly string[] Arches = ["x86_64", "aarch64"];
    private static readonly Regex CoreFile = new(@"^[A-Za-z0-9._-]+_libretro\.so$", RegexOptions.CultureInvariant);

    public static Catalog Empty { get; } = new([]);

    public Catalog(IReadOnlyList<CatalogApp> apps, int serial = 0, IReadOnlyList<CatalogApp>? betaApps = null, bool betaOn = false)
    {
        StableApps = apps;
        BetaApps = betaApps ?? [];
        BetaOn = betaOn;
        Apps = betaOn && BetaApps.Count > 0 ? [.. apps, .. BetaApps] : apps;
        Serial = serial;
    }

    /// <summary>The same list seen with "Include beta apps" on or off. Off: beta-only apps are not in <see cref="Apps"/> and no beta build is offered.</summary>
    public Catalog WithBeta(bool on) => on == BetaOn ? this : new Catalog(StableApps, Serial, BetaApps, on);

    /// <summary>True when "Include beta apps" is on for this view of the list.</summary>
    public bool BetaOn { get; }

    /// <summary>The ordinary apps only (what a box that does not know the beta channel sees).</summary>
    public IReadOnlyList<CatalogApp> StableApps { get; }

    /// <summary>The beta-only apps the list carries, whether or not they are shown.</summary>
    public IReadOnlyList<CatalogApp> BetaApps { get; }

    /// <summary>The beta build of this app that may be offered now (switch on and the list has one), else null.</summary>
    public CatalogPackage? BetaBuildOf(CatalogApp app) => BetaOn && !app.IsBetaOnly ? app.Beta : null;

    /// <summary>The anti-rollback counter of a feed or built-in list. 0 when the file has none.</summary>
    public int Serial { get; }

    /// <summary>The entries this version can show and install.</summary>
    public IReadOnlyList<CatalogApp> Apps { get; }

    public CatalogApp? Find(string? id) => id is null ? null : Apps.FirstOrDefault(a => a.Id == id);

    /// <summary>Like <see cref="Find"/> but also a beta-only app that is not shown right now (an installed one keeps its Home tile art with the switch off).</summary>
    public CatalogApp? FindAny(string? id) => Find(id) ?? (id is null ? null : BetaApps.FirstOrDefault(a => a.Id == id));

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

    public static Catalog Parse(string json, bool allowHttp = false) => TryParse(json, allowHttp, out var catalog) ? catalog : Empty;

    /// <summary>False when the text is not a catalog this version understands at all (bad JSON, another schema version).</summary>
    public static bool TryParse(string json, bool allowHttp, out Catalog catalog)
    {
        catalog = Empty;
        try
        {
            var doc = JsonSerializer.Deserialize<Doc>(json, AppsJson.Options);
            if (doc is null || doc.Version != KnownVersion)
            {
                return false;
            }

            var apps = new List<CatalogApp>();
            foreach (var app in doc.Apps ?? [])
            {
                if (app is not null && Usable(app, allowHttp) && apps.All(a => a.Id != app.Id))
                {
                    // A bad arcade object only drops arcade, never the app.
                    var kept = UsableArcade(app) ? app : app with { Arcade = null };
                    // Bad tile hints are dropped one by one, never the app (0.6.41).
                    // A bad app piece block is dropped the same way: the app is still listed, just without a piece of its own (0.6.47).
                    apps.Add(kept with { Tile = TileArtResolver.CleanTile(kept.Tile), Package = CleanPackage(kept, allowHttp) });
                }
            }

            // Beta (0.6.66): a beta build only counts on an app that has a usable stable piece, and only if it is a newer version than the stable one.
            for (var i = 0; i < apps.Count; i++)
            {
                apps[i] = apps[i] with { Beta = CleanBetaBuild(apps[i], allowHttp), Channel = null };
            }

            var betaApps = new List<CatalogApp>();
            foreach (var app in doc.BetaApps ?? [])
            {
                if (app is not null && app.Kind == PieceKind && Usable(app, allowHttp)
                    && apps.All(a => a.Id != app.Id) && betaApps.All(a => a.Id != app.Id)
                    && CleanPackage(app, allowHttp) is { Downloadable: true } package)
                {
                    betaApps.Add((app with { Tile = TileArtResolver.CleanTile(app.Tile), Package = package, Beta = null, Channel = BetaChannel }));
                }
            }

            var serial = doc.Serial is >= 1 and <= int.MaxValue ? (int)doc.Serial.Value : 0;
            catalog = new Catalog(apps, serial, betaApps);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public const int MaxNotes = 12;
    public const int MaxNoteLength = 200;
    private static readonly Regex AppVersion = new(@"^[0-9]+\.[0-9]+(\.[0-9]+)?$", RegexOptions.CultureInvariant);
    private static readonly Regex CouchboxVersion = new(@"^[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant);

    /// <summary>The app piece block if it is usable on a flatpak app, else null. Notes are trimmed to short plain lines.</summary>
    public static CatalogPackage? CleanPackage(CatalogApp app, bool allowHttp)
    {
        var p = app.Package;
        if (p is null || app.Kind is not (FlatpakKind or PieceKind) || p.Version is null || !AppVersion.IsMatch(p.Version) || p.Compat < 1
            || (p.TestedWith is not null && !CouchboxVersion.IsMatch(p.TestedWith))
            || (p.NeedsCouchbox is not null && !CouchboxVersion.IsMatch(p.NeedsCouchbox)))
        {
            return null;
        }

        if (p.Url is not null || p.Sha256 is not null || p.Size != 0)
        {
            if (p.Url is null || !Uri.TryCreate(p.Url, UriKind.Absolute, out var uri)
                || !(uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
                || !uri.AbsolutePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                || p.Size <= 0 || p.Size > 64 * 1024 * 1024 || p.Sha256 is null || !Hex64.IsMatch(p.Sha256))
            {
                return null;
            }
        }

        var notes = (p.Notes ?? []).Select(n => n.Trim()).Where(n => n.Length > 0)
            .Select(n => n.Length > MaxNoteLength ? n[..(MaxNoteLength - 1)] + "…" : n).Take(MaxNotes).ToList();
        return p with { Notes = notes };
    }

    /// <summary>The beta build of an app if it is usable (a full package, downloadable, newer than the stable one), else null.</summary>
    private static CatalogPackage? CleanBetaBuild(CatalogApp app, bool allowHttp)
    {
        if (app.Beta is null || app.Package is not { Version: not null } stable
            || CleanPackage(app with { Package = app.Beta }, allowHttp) is not { Downloadable: true } beta
            || Host.AppManifest.ParseVersion(beta.Version) is not { } betaVersion
            || Host.AppManifest.ParseVersion(stable.Version) is not { } stableVersion || betaVersion <= stableVersion)
        {
            return null;
        }

        return beta;
    }

    private static bool Usable(CatalogApp a, bool allowHttp)
    {
        if (a.Kind is not (FlatpakKind or SystemKind or PieceKind) || a.Id is null || !Id.IsMatch(a.Id)
            || string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Short)
            || a.Architectures is not { Count: > 0 } || a.NeedBytes < 0)
        {
            return false;
        }

        return a.Kind switch
        {
            SystemKind => UsableSystem(a, allowHttp),
            PieceKind => UsablePiece(a),
            _ => UsableFlatpak(a),
        };
    }

    /// <summary>
    /// A piece app has nothing but its piece: no flatpak, cores, systems or system block, a size to show, and the piece itself
    /// (a version and a place to get it). The piece block is checked in full by <see cref="CleanPackage"/> after this.
    /// </summary>
    private static bool UsablePiece(CatalogApp a) =>
        a.Flatpak is null && a.Cores is null && a.System is null && a.GameSystems.Count == 0 && a.Arcade is null
        && !string.IsNullOrWhiteSpace(a.Size) && !string.IsNullOrWhiteSpace(a.Download)
        && a.Package is { Version: not null, Url: not null };

    private static bool UsableFlatpak(CatalogApp a)
    {
        var f = a.Flatpak;
        var c = a.Cores;
        if (f is null || f.Ref is null || !Ref.IsMatch(f.Ref) || string.IsNullOrEmpty(f.AppId)
            || !f.Ref.StartsWith("app/" + f.AppId + "/", StringComparison.Ordinal)
            || string.IsNullOrEmpty(f.Remote) || f.Commit is null || !Hex64.IsMatch(f.Commit))
        {
            return false;
        }

        if (!UsableExtensions(a, f))
        {
            return false;
        }

        if (c is null && a.Id != GamesAppId && a.GameSystems.Count == 0 && a.Arcade is null)
        {
            // A plain flatpak app (Plex): the flatpak block above is all it needs. Only the games app must have cores.
            return true;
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
        return a.GameSystems.All(s => s is not null && c.Files.Any(x => x.Name == s.Core) && s.Extensions is { Count: > 0 }
            && (s.FallbackCore is null || (CoreFile.IsMatch(s.FallbackCore) && c.Files.Any(x => x.Name == s.FallbackCore))));
    }

    /// <summary>
    /// The optional extensions: only on a plain flatpak app (no cores), at most <see cref="MaxExtensions"/>, each a
    /// runtime ref of an architecture the app has, with a full commit, none twice.
    /// </summary>
    private static bool UsableExtensions(CatalogApp a, CatalogFlatpak f)
    {
        if (f.Extensions is null)
        {
            return true;
        }

        if (a.Cores is not null || a.Id == GamesAppId || f.Extensions.Count > MaxExtensions)
        {
            return false;
        }

        var seen = new HashSet<string>();
        foreach (var e in f.Extensions)
        {
            if (e is null || e.Ref is null || e.Commit is null || !Hex64.IsMatch(e.Commit))
            {
                return false;
            }

            var m = ExtensionRef.Match(e.Ref);
            if (!m.Success || a.Architectures?.Contains(m.Groups[1].Value) != true || !seen.Add(e.Ref))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a ref is a plain runtime ref ("runtime/id/arch/branch"): used before one is ever passed to flatpak.</summary>
    public static bool IsExtensionRef(string? reference) => reference is not null && ExtensionRef.IsMatch(reference);

    /// <summary>The arcade object is the id "arcade", a short plain name, and a core that is one of the app's core files.</summary>
    private static bool UsableArcade(CatalogApp a) =>
        a.Arcade is null
        || (a.Kind == FlatpakKind && a.Arcade is { Id: ArcadeId, Name: { Length: > 0 and <= 30 } name, Core: { } core }
            && !string.IsNullOrWhiteSpace(name) && (a.Cores?.Files?.Any(f => f.Name == core) ?? false));

    // ---- the system kind ------------------------------------------------------------------

    private static bool UsableSystem(CatalogApp a, bool allowHttp)
    {
        var sys = a.System;
        if (string.IsNullOrWhiteSpace(a.Size) || string.IsNullOrWhiteSpace(a.Download)
            || sys is null || sys.Version is null || !SystemVersion.IsMatch(sys.Version)
            || sys.Payloads is not { Count: > 0 and <= 4 } || sys.Service is null)
        {
            return false;
        }

        var seen = new HashSet<string>();
        foreach (var p in sys.Payloads)
        {
            if (p is null || p.Arch is null || !Arches.Contains(p.Arch) || !seen.Add(p.Arch)
                || !UsablePayload(p, allowHttp))
            {
                return false;
            }
        }

        // The service starts one of the payload's files, and every payload must have it as an executable.
        var service = sys.Service;
        if (service.Exec is null || !SafeName(service.Exec) || (service.Args?.Count ?? 0) > 16
            || (service.Args ?? []).Any(arg => !ValidArg(arg)))
        {
            return false;
        }

        return sys.Payloads.All(p => p.Files!.Any(f => f.Name == service.Exec && f.Executable));
    }

    private static bool UsablePayload(SystemPayload p, bool allowHttp)
    {
        if (p.Url is null || !Uri.TryCreate(p.Url, UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
            || !(uri.AbsolutePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                 || uri.AbsolutePath.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
            || p.Size <= 0 || p.Sha256 is null || !Hex64.IsMatch(p.Sha256)
            || p.Files is not { Count: > 0 and <= 64 })
        {
            return false;
        }

        if (!string.IsNullOrEmpty(p.Prefix) && (!p.Prefix.EndsWith('/') || !SafeName(p.Prefix.TrimEnd('/'))))
        {
            return false;
        }

        var names = new HashSet<string>();
        return p.Files.All(f => f is not null && f.Name is not null && SafeName(f.Name) && names.Add(f.Name)
                                && f.Sha256 is not null && Hex64.IsMatch(f.Sha256));
    }

    /// <summary>A relative path of plain characters: no "..", no leading or doubled slash, no "." parts.</summary>
    public static bool SafeName(string name) =>
        SystemName.IsMatch(name) && !name.StartsWith('/') && !name.EndsWith('/')
        && name.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));

    /// <summary>An argument of a system service: plain characters, plus {state} {run} {app}; any other brace is invalid.</summary>
    public static bool ValidArg(string? arg)
    {
        if (string.IsNullOrEmpty(arg) || arg.Length > 200)
        {
            return false;
        }

        var rest = arg;
        foreach (var holder in Placeholders)
        {
            rest = rest.Replace(holder, string.Empty, StringComparison.Ordinal);
        }

        return rest.Length == 0 || (!rest.Contains('{') && !rest.Contains('}') && ArgChars.IsMatch(rest));
    }
}
