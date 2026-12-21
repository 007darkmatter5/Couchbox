using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps.Host;

/// <summary>
/// The shared app API: the set of features Couchbox gives every app (the PIN prompt, folders, starting full-screen programs,
/// the Home button, Back, the Loading screens, and from 0.6.48 the sign-in, PIN gate and page frame of the web page). It has one number. Couchbox says which numbers it can run; each app
/// version says which one it was built for.
/// </summary>
public static class AppApi
{
    /// <summary>The number this Couchbox builds apps for.</summary>
    public const int Current = 3;

    /// <summary>
    /// The numbers this Couchbox runs: the current one, the previous one and 1 (Plex Player 1.0 is still built for it).
    /// Number 2 (0.6.48) adds the app's own pages on the computer web page (<c>IWebPart</c>), so an app can change them without a
    /// Couchbox update. An app built for 2 is not run by Couchbox 0.6.47, which says it needs a Couchbox update and keeps the app it has.
    /// </summary>
    public static IReadOnlyList<int> Supported { get; } = [1, 2, 3];

    /// <summary>
    /// Number 3 (0.6.50) adds the game engines (<c>IGameEngine</c>), systems, endpoints and hardware rows an app brings (Retro Games' runner, library scan and
    /// controller maps moved out of Couchbox). Retro Games 1.2 asks for 3, so Couchbox 0.6.49 and earlier (which run only 1 and 2) never load it: they keep
    /// their built-in copy and say a Couchbox update is needed first. Plex Player needs nothing new and stays on 1. No Retro Games piece for 1 or 2 is
    /// ever on the list again (1.1 only ever existed built into the image), and one would be older than the built-in 1.2 anyway.
    /// </summary>
}

/// <summary>The one class an app assembly exports. Couchbox makes it once when the app is loaded.</summary>
public interface ICouchboxApp
{
    string Id { get; }

    /// <summary>Anything the app's own screens need registered. Called before the launcher starts serving.</summary>
    void ConfigureServices(IServiceCollection services);
}

public sealed record AppFile(string? Name, string? Sha256);

/// <summary>app.json: what an app piece is. Written by the build tool; read here and by the helper that installs it.</summary>
public sealed record AppManifest(
    int Format,
    string Id,
    string Name,
    string Version,
    int Compat,
    string? TestedWith,
    string Assembly,
    string Module,
    List<string>? Routes,
    List<AppFile>? Files,
    List<string>? WebRoutes = null,
    List<AppEmulator>? Emulators = null)
{
    public const int KnownFormat = 1;
    public const string FileName = "app.json";

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);
    private static readonly Regex AssemblyPattern = new(@"^[A-Za-z0-9._-]{1,100}\.dll$", RegexOptions.CultureInvariant);
    private static readonly Regex TypePattern = new(@"^[A-Za-z0-9._+]{1,200}$", RegexOptions.CultureInvariant);
    private static readonly Regex RoutePattern = new(@"^/[a-z0-9/-]{0,40}$", RegexOptions.CultureInvariant);

    public IReadOnlyList<string> RouteList => Routes ?? [];

    /// <summary>The addresses of the app's pages on the computer web page ("/games", "/games-library"); empty for an app without any.</summary>
    public IReadOnlyList<string> WebRouteList => WebRoutes ?? [];

    /// <summary>The programs this piece needs installed besides itself (Retro Games: a standalone emulator); empty for most apps.</summary>
    public IReadOnlyList<AppEmulator> EmulatorList => Emulators ?? [];

    public static Version? ParseVersion(string? text) =>
        text is { Length: > 0 and <= 20 } && Regex.IsMatch(text, @"^[0-9]+\.[0-9]+(\.[0-9]+)?$") && System.Version.TryParse(text, out var v) ? v : null;

    /// <summary>Reads and checks a manifest. Null when it is missing, unreadable or not something this version understands.</summary>
    /// <summary>
    /// The most an app.json may hold (0.6.55: 512 KB, was 64 KB). A piece that names a program as a payload lists every file of it with its sha256
    /// (Recomps: about 460 files, 76 KB), and the helper accepts up to 4000 files per payload.
    /// </summary>
    public const int MaxManifestBytes = 512 * 1024;

    public static AppManifest? Read(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxManifestBytes)
            {
                return null;
            }

            var m = JsonSerializer.Deserialize<AppManifest>(File.ReadAllText(path), AppsJson.Options);
            return m is not null && m.IsValid() ? m : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool IsValid() =>
        Format == KnownFormat
        && IdPattern.IsMatch(Id ?? string.Empty)
        && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 60
        && ParseVersion(Version) is not null
        && Compat >= 1
        && AssemblyPattern.IsMatch(Assembly ?? string.Empty)
        && TypePattern.IsMatch(Module ?? string.Empty)
        && RouteList.All(r => RoutePattern.IsMatch(r))
        && WebRouteList.All(r => RoutePattern.IsMatch(r))
        && EmulatorList.Count <= AppEmulator.MaxPerPiece && EmulatorList.All(e => e is not null && e.IsValid(allowHttp: true)) && EmulatorList.Select(e => e.Id).Distinct().Count() == EmulatorList.Count
        && Files is { Count: > 0 } files
        && files.All(f => f.Name is { Length: > 0 } n && !n.Contains('/') && !n.Contains('\\') && n != ".." && f.Sha256 is { Length: 64 })
        && files.Any(f => f.Name == Assembly);

    public Version ParsedVersion => ParseVersion(Version)!;
}

public enum AppSource
{
    BuiltIn,
    Installed,
}

/// <summary>One copy of an app on the box: the one in the image or an installed one.</summary>
public sealed record AppCandidate(AppManifest Manifest, string Dir, AppSource Source)
{
    public string Path => System.IO.Path.Combine(Dir, Manifest.Assembly);
}

/// <summary>Why an app has no screens right now.</summary>
public enum AppProblem
{
    None,

    /// <summary>Nothing on the box has this app.</summary>
    Missing,

    /// <summary>Copies exist but none runs on this Couchbox: "needs a Couchbox update".</summary>
    NeedsCouchbox,

    /// <summary>Copies exist but each one was set aside or would not start.</summary>
    SetAside,
}

/// <summary>What happened to one app at start: the copy in use, copies that were passed over, and why there is none.</summary>
public sealed record AppSelection(string Id, string Name, AppCandidate? Chosen, AppProblem Problem, IReadOnlyList<string> Notes, IReadOnlyList<string> Routes)
{
    /// <summary>The addresses of the app's computer web pages, from the manifests of every copy on the box.</summary>
    public IReadOnlyList<string> WebRoutes { get; init; } = [];

    public bool Loaded => Chosen is not null;

    public string? Version => Chosen?.Manifest.Version;

    public bool UsingBuiltIn => Chosen?.Source == AppSource.BuiltIn;
}

/// <summary>The set-aside list and the first-start trial of each app, kept by the launcher user (nothing here is trusted for anything but "skip this one").</summary>
public sealed class AppState(AppsPaths paths)
{
    public const int TrialLimit = 2;

    private string Dir(string id) => System.IO.Path.Combine(paths.AppStateDir, id);

    private string BadFile(string id) => System.IO.Path.Combine(Dir(id), "set-aside");

    private string TrialFile(string id) => System.IO.Path.Combine(Dir(id), "trial");

    private string GoodFile(string id) => System.IO.Path.Combine(Dir(id), "proven");

    public IReadOnlySet<string> SetAside(string id) => ReadLines(BadFile(id)).ToHashSet(StringComparer.Ordinal);

    public bool IsSetAside(string id, string version) => SetAside(id).Contains(version);

    public void SetAsideNow(string id, string version, string why, Action<string>? log = null)
    {
        (log ?? Console.Error.WriteLine)($"couchbox-apps: {id} {version} set aside ({why})");
        try
        {
            Directory.CreateDirectory(Dir(id));
            File.AppendAllLines(BadFile(id), [version]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Without a place to remember it, the next start tries again and sets it aside again.
        }
    }

    /// <summary>Forgets that a version was set aside (a fresh install of that same version replaces it).</summary>
    public void Clear(string id, string version)
    {
        try
        {
            var rest = ReadLines(BadFile(id)).Where(v => v != version).ToList();
            if (rest.Count == 0)
            {
                File.Delete(BadFile(id));
            }
            else
            {
                File.WriteAllLines(BadFile(id), rest);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The last version of the app that ran long enough to be trusted, or null.</summary>
    public string? Proven(string id) => ReadLines(GoodFile(id)).FirstOrDefault();

    /// <summary>
    /// A version that has not proven itself is on trial. Starting it counts an attempt; reaching <see cref="TrialLimit"/> attempts
    /// without the launcher staying up long enough to call it proven means it is set aside (a version that crashes the launcher).
    /// Returns false when this start used up the attempts.
    /// </summary>
    public bool BeginTrial(string id, string version)
    {
        if (Proven(id) == version)
        {
            return true;
        }

        var attempts = 0;
        var line = ReadLines(TrialFile(id)).FirstOrDefault()?.Split(' ');
        if (line is { Length: 2 } && line[0] == version && int.TryParse(line[1], out var n))
        {
            attempts = n;
        }

        if (attempts >= TrialLimit)
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Dir(id));
            File.WriteAllText(TrialFile(id), $"{version} {attempts + 1}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return true;
    }

    /// <summary>
    /// Gives back the attempt <see cref="BeginTrial"/> counted for this start. Used when the launcher is stopped on purpose (a Store install,
    /// update or removal restarting it, or the box shutting down): that is not the app crashing the launcher, so it must not count toward
    /// <see cref="TrialLimit"/>. A genuine crash never gets here, so its attempt stays counted.
    /// </summary>
    public void RefundTrial(string id, string version)
    {
        try
        {
            var line = ReadLines(TrialFile(id)).FirstOrDefault()?.Split(' ');
            if (line is not { Length: 2 } || line[0] != version || !int.TryParse(line[1], out var n))
            {
                return;
            }

            if (n <= 1)
            {
                File.Delete(TrialFile(id));
            }
            else
            {
                File.WriteAllText(TrialFile(id), $"{version} {n - 1}\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Forgets everything kept for an app: set-aside list, trial and proven marks (its Remove, or a clean reinstall).</summary>
    public void Forget(string id)
    {
        try
        {
            if (Directory.Exists(Dir(id)))
            {
                Directory.Delete(Dir(id), recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Forgets that a version was on trial, so a fresh copy of it starts with all its attempts.</summary>
    public void ResetTrial(string id)
    {
        try
        {
            File.Delete(TrialFile(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void MarkProven(string id, string version)
    {
        try
        {
            Directory.CreateDirectory(Dir(id));
            File.WriteAllText(GoodFile(id), version + "\n");
            if (File.Exists(TrialFile(id)))
            {
                File.Delete(TrialFile(id));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static IEnumerable<string> ReadLines(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0).ToList() : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>
/// Finds the apps on the box, picks for each the newest copy that fits this Couchbox (the one built into the image or an installed one),
/// and loads it. A copy that does not fit, is damaged, will not load or keeps crashing the launcher is passed over for the next one.
/// </summary>
public static class AppHost
{
    private static readonly Regex Id = new("^[a-z0-9][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);

    /// <summary>Every copy of every app on the box that has a readable manifest, whether or not it can run.</summary>
    public static IReadOnlyList<AppCandidate> Discover(AppsPaths paths)
    {
        var found = new List<AppCandidate>();
        foreach (var (root, source) in new[] { (paths.BuiltinAppsDir, AppSource.BuiltIn), (paths.PackagesDir, AppSource.Installed) })
        {
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                foreach (var idDir in Directory.EnumerateDirectories(root))
                {
                    var id = System.IO.Path.GetFileName(idDir);
                    if (!Id.IsMatch(id) || id.StartsWith('.'))
                    {
                        continue;
                    }

                    // The image holds one copy right in the app's folder; installed ones sit in a folder per version.
                    var dirs = source == AppSource.BuiltIn ? [idDir] : Directory.EnumerateDirectories(idDir).ToArray();
                    foreach (var dir in dirs)
                    {
                        if (AppManifest.Read(dir) is { } manifest && manifest.Id == id
                            && (source == AppSource.BuiltIn || System.IO.Path.GetFileName(dir) == manifest.Version))
                        {
                            found.Add(new AppCandidate(manifest, dir, source));
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read has no apps in it.
            }
        }

        return found;
    }

    /// <summary>The files named in the manifest are all there and match their checksums (an installed copy that was damaged fails here).</summary>
    public static bool FilesMatch(AppCandidate candidate, out string why)
    {
        why = string.Empty;
        try
        {
            foreach (var file in candidate.Manifest.Files!)
            {
                var path = System.IO.Path.Combine(candidate.Dir, file.Name!);
                if (!File.Exists(path))
                {
                    why = "a file is missing";
                    return false;
                }

                using var stream = File.OpenRead(path);
                var sum = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                if (!string.Equals(sum, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    why = "a file does not match its checksum";
                    return false;
                }
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            why = "a file could not be read";
            return false;
        }
    }

    /// <summary>
    /// The order copies are tried: newest version first; for the same version the one in the image (read-only) first.
    /// Only copies that fit <paramref name="supported"/> are in it.
    /// </summary>
    public static IReadOnlyList<AppCandidate> Order(IEnumerable<AppCandidate> candidates, IReadOnlyCollection<int> supported) =>
        candidates.Where(c => supported.Contains(c.Manifest.Compat))
            .OrderByDescending(c => c.Manifest.ParsedVersion)
            .ThenBy(c => c.Source)
            .ToList();

    /// <summary>
    /// Works out, for every app on the box, which copy is used. <paramref name="activate"/> loads one copy and throws if it cannot be
    /// used (tests pass a fake; the real one is <see cref="LoadReal"/>). Nothing here ever throws.
    /// </summary>
    public static IReadOnlyList<AppSelection> Select(
        AppsPaths paths,
        AppState state,
        IReadOnlyCollection<int> supported,
        Action<AppCandidate> activate,
        Action<string>? log = null)
    {
        var say = log ?? Console.Error.WriteLine;
        var all = Discover(paths);
        var results = new List<AppSelection>();
        foreach (var group in all.GroupBy(c => c.Manifest.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var id = group.Key;
            var name = group.OrderByDescending(c => c.Manifest.ParsedVersion).First().Manifest.Name;
            var routes = group.SelectMany(c => c.Manifest.RouteList).Distinct().ToList();
            var notes = new List<string>();
            AppCandidate? chosen = null;
            var fits = Order(group, supported);
            var tried = 0;
            foreach (var candidate in fits)
            {
                var version = candidate.Manifest.Version;
                if (state.IsSetAside(id, version) && candidate.Source == AppSource.Installed)
                {
                    notes.Add($"{version} was set aside earlier");
                    continue;
                }

                tried++;
                if (candidate.Source == AppSource.Installed && !FilesMatch(candidate, out var why))
                {
                    state.SetAsideNow(id, version, why, say);
                    notes.Add($"{version} is damaged ({why})");
                    continue;
                }

                // A copy in the image is part of the same read-only image as Couchbox: it is never set aside by the trial rule.
                if (candidate.Source == AppSource.Installed && !state.BeginTrial(id, version))
                {
                    state.SetAsideNow(id, version, "kept stopping the launcher", say);
                    notes.Add($"{version} kept stopping the launcher");
                    continue;
                }

                try
                {
                    activate(candidate);
                    chosen = candidate;
                    break;
                }
                catch (Exception e)
                {
                    notes.Add($"{version} would not start ({e.GetType().Name})");
                    if (candidate.Source == AppSource.Installed)
                    {
                        state.SetAsideNow(id, version, "would not start: " + e.GetType().Name, say);
                    }
                    else
                    {
                        say($"couchbox-apps: the built-in {id} {version} would not start: {e.GetType().Name}");
                    }
                }
            }

            var problem = chosen is not null ? AppProblem.None
                : fits.Count == 0 ? AppProblem.NeedsCouchbox
                : AppProblem.SetAside;
            say(chosen is null
                ? $"couchbox-apps: {id}: no copy can run ({problem})"
                : $"couchbox-apps: {id} {chosen.Manifest.Version} ({(chosen.Source == AppSource.BuiltIn ? "built in" : "installed")})");
            results.Add(new AppSelection(id, name, chosen, problem, notes, routes) { WebRoutes = group.SelectMany(c => c.Manifest.WebRouteList).Distinct().ToList() });
        }

        return results;
    }

    /// <summary>
    /// Picks and loads the app copies and registers what the chosen copies put in the launcher's services (their screens' helpers and, from
    /// shared app API 2, their computer web part). A copy's services are added only when it started: one that fails halfway adds nothing,
    /// so a copy that is passed over never leaves a web page or a helper behind. <paramref name="load"/> is <see cref="LoadReal"/> in the launcher.
    /// </summary>
    public static IReadOnlyList<AppSelection> Load(
        AppsPaths paths,
        AppState state,
        IReadOnlyCollection<int> supported,
        IServiceCollection services,
        List<Assembly> assemblies,
        Func<AppCandidate, (Assembly Assembly, ICouchboxApp Module)> load,
        Action<string>? log = null) =>
        Select(paths, state, supported, candidate =>
        {
            var (assembly, module) = load(candidate);
            var own = new ServiceCollection();
            module.ConfigureServices(own);
            foreach (var descriptor in own)
            {
                services.Add(descriptor);
            }

            assemblies.Add(assembly);
        }, log);

    /// <summary>Loads one copy into an assembly context of its own and checks that it is the app the manifest says. Throws if not.</summary>
    public static (Assembly Assembly, ICouchboxApp Module) LoadReal(AppCandidate candidate)
    {
        var name = AssemblyName.GetAssemblyName(candidate.Path);
        if (AssemblyLoadContext.Default.Assemblies.Any(a => a.GetName().Name == name.Name))
        {
            throw new InvalidOperationException("an assembly of that name is already loaded");
        }

        var context = new AppLoadContext($"couchbox-app-{candidate.Manifest.Id}-{candidate.Manifest.Version}");
        var assembly = context.LoadFromAssemblyPath(candidate.Path);
        // Force every type to resolve now, so an app built against a Couchbox that is newer (or older) than this one fails here, not on a page.
        _ = assembly.GetTypes();
        var type = assembly.GetType(candidate.Manifest.Module, throwOnError: true)!;
        if (Activator.CreateInstance(type) is not ICouchboxApp module || module.Id != candidate.Manifest.Id)
        {
            throw new InvalidOperationException("the app does not say it is the app its manifest names");
        }

        return (assembly, module);
    }
}

/// <summary>
/// Where one app copy is loaded. An app is compiled against the Couchbox that built it, so it names that Couchbox's exact assembly
/// version; the box may run a different (newer or previous) Couchbox that still speaks the same shared app API number.
/// The app's Couchbox reference therefore binds to the Couchbox that is running, whatever version it was compiled against.
/// If a feature it needs is missing, the types fail to load and the copy is set aside, as for any copy that will not start.
/// </summary>
public sealed class AppLoadContext(string name) : AssemblyLoadContext(name, isCollectible: false)
{
    public const string CouchboxAssembly = "Couchbox.Launcher";

    protected override Assembly? Load(AssemblyName assemblyName) => Resolve(assemblyName);

    public static Assembly? Resolve(AssemblyName assemblyName) =>
        string.Equals(assemblyName.Name, CouchboxAssembly, StringComparison.Ordinal) ? typeof(AppLoadContext).Assembly : null;
}
