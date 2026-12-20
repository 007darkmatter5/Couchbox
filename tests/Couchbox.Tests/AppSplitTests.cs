using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Builds app pieces (folders with an app.json and one file) and package archives the way scripts/build-apps.py does.</summary>
internal static class SplitKit
{
    public static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static byte[] DllBytes(string id, string version) => Encoding.UTF8.GetBytes($"pretend dll of {id} {version}");

    public static object ManifestFor(string id, string name, string version, int compat, byte[] dll, string testedWith = "0.6.47", string asm = "App.dll") => new
    {
        format = 1,
        id,
        name,
        version,
        compat,
        testedWith,
        assembly = asm,
        module = "Some.Module",
        routes = new[] { "/" + id },
        files = new[] { new { name = asm, sha256 = Sha(dll) } },
    };

    public static string Write(string dir, string id, string name, string version, int compat = 1, bool damaged = false)
    {
        Directory.CreateDirectory(dir);
        var dll = DllBytes(id, version);
        File.WriteAllText(Path.Combine(dir, "app.json"), JsonSerializer.Serialize(ManifestFor(id, name, version, compat, dll)));
        File.WriteAllBytes(Path.Combine(dir, "App.dll"), damaged ? Encoding.UTF8.GetBytes("tampered") : dll);
        return dir;
    }

    public static string Builtin(AppsPaths paths, string id, string name, string version, int compat = 1) =>
        Write(Path.Combine(paths.BuiltinAppsDir, id), id, name, version, compat);

    public static string Installed(AppsPaths paths, string id, string name, string version, int compat = 1, bool damaged = false) =>
        Write(Path.Combine(paths.PackagesDir, id, version), id, name, version, compat, damaged);

    /// <summary>A .tar.gz package of an app piece (app.json and App.dll at the top, as the build tool writes it).</summary>
    public static byte[] Package(string id, string name, string version, int compat = 1, byte[]? dllOverride = null)
    {
        var dll = DllBytes(id, version);
        var manifest = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ManifestFor(id, name, version, compat, dll)));
        using var raw = new MemoryStream();
        using (var gz = new GZipStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gz, leaveOpen: true))
        {
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "app.json") { DataStream = new MemoryStream(manifest) });
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "App.dll") { DataStream = new MemoryStream(dllOverride ?? dll) });
        }

        return raw.ToArray();
    }

    public static string CatalogJson(string package, string id = "games") => TestCatalog.Json(extra: package.Length == 0 ? string.Empty : $"\"package\": {package},")
        .Replace("\"id\": \"games\"", $"\"id\": \"{id}\"");

    public static string PackageBlock(string version, int compat = 1, string? needs = null, string? url = null, byte[]? bytes = null, string[]? notes = null) =>
        "{ \"version\": \"" + version + "\", \"compat\": " + compat + ", \"testedWith\": \"0.6.47\""
        + (needs is null ? string.Empty : ", \"needsCouchbox\": \"" + needs + "\"")
        + (url is null ? string.Empty : ", \"url\": \"" + url + "\", \"size\": " + (bytes?.Length ?? 0) + ", \"sha256\": \"" + Sha(bytes ?? []) + "\"")
        + (notes is null ? string.Empty : ", \"notes\": [" + string.Join(",", notes.Select(n => "\"" + n + "\"")) + "]")
        + " }";
}

public abstract class SplitTestBase : AppsTestBase
{
    protected SplitTestBase()
    {
        Split = Paths with { BuiltinAppsDir = Path.Combine(Tmp.FullName, "builtin") };
    }

    /// <summary>The paths with an image folder for the built-in app pieces.</summary>
    protected AppsPaths Split { get; }

    protected AppState State => new(Split);
}

public class AppHostSelectionTests : SplitTestBase
{
    private IReadOnlyList<AppSelection> Select(Action<AppCandidate>? activate = null, IReadOnlyCollection<int>? supported = null) =>
        AppHost.Select(Split, State, supported ?? [1], activate ?? (_ => { }), _ => { });

    [Fact]
    public void The_built_in_copy_is_used_when_nothing_is_installed()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var one = Assert.Single(Select());
        Assert.Equal("1.0", one.Version);
        Assert.True(one.UsingBuiltIn);
        Assert.Equal(AppProblem.None, one.Problem);
    }

    [Fact]
    public void A_newer_installed_copy_wins_over_the_built_in_one()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        var one = Assert.Single(Select());
        Assert.Equal("1.1", one.Version);
        Assert.False(one.UsingBuiltIn);
    }

    [Fact]
    public void A_newer_built_in_copy_wins_over_an_older_installed_one_after_a_couchbox_update()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.2");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        Assert.Equal("1.2", Assert.Single(Select()).Version);
    }

    [Fact]
    public void The_same_version_installed_and_built_in_uses_the_one_in_the_image()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.0");
        Assert.True(Assert.Single(Select()).UsingBuiltIn);
    }

    [Fact]
    public void A_copy_that_needs_a_newer_api_than_this_couchbox_runs_is_passed_over_for_the_built_in_one()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 2);
        var one = Assert.Single(Select());
        Assert.Equal("1.0", one.Version);
        Assert.Equal(AppProblem.None, one.Problem);
    }

    [Fact]
    public void When_no_copy_fits_the_app_needs_a_couchbox_update_and_keeps_its_name_and_routes()
    {
        SplitKit.Installed(Split, "games", "Retro Games", "1.8", compat: 2);
        var one = Assert.Single(Select());
        Assert.Null(one.Chosen);
        Assert.Equal(AppProblem.NeedsCouchbox, one.Problem);
        Assert.Equal("Retro Games needs a Couchbox update.", AppRegistry.Unavailable(one));
        Assert.Equal(["/games"], one.Routes);
    }

    [Fact]
    public void A_damaged_installed_copy_is_set_aside_and_the_built_in_one_is_used()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1", damaged: true);
        Assert.Equal("1.0", Assert.Single(Select()).Version);
        Assert.True(State.IsSetAside("games", "1.1"));
        // The next start does not even try it again.
        Assert.Equal("1.0", Assert.Single(Select()).Version);
    }

    [Fact]
    public void An_installed_copy_that_will_not_start_is_set_aside_and_the_previous_installed_copy_is_used()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        SplitKit.Installed(Split, "games", "Retro Games", "1.2");
        var tried = new List<string>();
        var result = Assert.Single(Select(c =>
        {
            tried.Add(c.Manifest.Version);
            if (c.Manifest.Version == "1.2")
            {
                throw new InvalidOperationException("boom");
            }
        }));
        Assert.Equal(["1.2", "1.1"], tried);
        Assert.Equal("1.1", result.Version);
        Assert.True(State.IsSetAside("games", "1.2"));
        Assert.Contains(result.Notes, n => n.Contains("1.2 would not start", StringComparison.Ordinal));
    }

    [Fact]
    public void When_the_built_in_copy_will_not_start_either_the_app_is_set_aside_but_still_known_so_its_tile_stays()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var one = Assert.Single(Select(_ => throw new InvalidOperationException("boom")));
        Assert.Null(one.Chosen);
        Assert.Equal(AppProblem.SetAside, one.Problem);
        Assert.Equal("Retro Games can't start right now. Couchbox will try again after the next update.", AppRegistry.Unavailable(one));
    }

    [Fact]
    public void An_installed_copy_that_keeps_stopping_the_launcher_is_set_aside_on_the_third_start()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        Assert.Equal("1.1", Assert.Single(Select()).Version); // start 1: on trial
        Assert.Equal("1.1", Assert.Single(Select()).Version); // start 2: still on trial
        Assert.Equal("1.0", Assert.Single(Select()).Version); // start 3: it never lasted a minute twice
        Assert.True(State.IsSetAside("games", "1.1"));
    }

    [Fact]
    public void A_copy_that_stayed_up_is_proven_and_never_set_aside_by_the_trial_rule()
    {
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal("1.1", Assert.Single(Select()).Version);
            State.MarkProven("games", "1.1");
        }

        Assert.False(State.IsSetAside("games", "1.1"));
    }

    [Fact]
    public void Each_app_is_chosen_on_its_own()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Builtin(Split, "plex", "Plex Player", "1.0");
        SplitKit.Installed(Split, "plex", "Plex Player", "1.1");
        var all = Select();
        Assert.Equal(["games 1.0", "plex 1.1"], all.Select(a => $"{a.Id} {a.Version}").ToArray());
    }

    [Fact]
    public void The_registry_knows_which_app_owns_an_address_and_when_the_launcher_is_behind_the_disk()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var registry = new AppRegistry(Select(), []);
        Assert.Equal("games", registry.OwnerOf("games/box-art")?.Id);
        Assert.Equal("games", registry.OwnerOf("/games?x=1")?.Id);
        Assert.Null(registry.OwnerOf("settings/updates"));
        Assert.False(registry.IsStale(Split, State));
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        Assert.True(registry.IsStale(Split, State));
        State.SetAsideNow("games", "1.1", "test", _ => { });
        Assert.False(registry.IsStale(Split, State));
    }

    [Theory]
    [InlineData("""{"format":2,"id":"games","name":"G","version":"1.0","compat":1,"assembly":"A.dll","module":"A.B","files":[{"name":"A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"Games!","name":"G","version":"1.0","compat":1,"assembly":"A.dll","module":"A.B","files":[{"name":"A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"one","compat":1,"assembly":"A.dll","module":"A.B","files":[{"name":"A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"1.0","compat":0,"assembly":"A.dll","module":"A.B","files":[{"name":"A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"1.0","compat":1,"assembly":"../A.dll","module":"A.B","files":[{"name":"A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"1.0","compat":1,"assembly":"A.dll","module":"A.B","files":[{"name":"../A.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"1.0","compat":1,"assembly":"A.dll","module":"A.B","files":[]}""")]
    [InlineData("""{"format":1,"id":"games","name":"G","version":"1.0","compat":1,"assembly":"A.dll","module":"A.B","files":[{"name":"B.dll","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}""")]
    [InlineData("not json")]
    public void A_manifest_that_is_not_exactly_right_is_not_an_app(string json)
    {
        var dir = Path.Combine(Tmp.FullName, "m");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "app.json"), json);
        Assert.Null(AppManifest.Read(dir));
    }

    [Fact]
    public void This_couchbox_runs_api_two_and_one_and_the_shipped_apps_ask_for_a_number_it_runs()
    {
        Assert.Equal(3, AppApi.Current);
        Assert.Equal([1, 2, 3], AppApi.Supported);
        var seen = new Dictionary<string, (string Version, int Compat)>();
        foreach (var src in Directory.EnumerateFiles(RepoRoot("src"), "app.src.json", SearchOption.AllDirectories).Where(f => !f.Contains("/bin/") && !f.Contains("/obj/")))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(src));
            var compat = doc.RootElement.GetProperty("compat").GetInt32();
            Assert.Contains(compat, AppApi.Supported);
            seen[doc.RootElement.GetProperty("id").GetString()!] = (doc.RootElement.GetProperty("version").GetString()!, compat);
        }

        // Retro Games 1.2 brought its own game runner, library scan and controller maps (number 3); 1.3 added GameCube and 1.4 moved Controls, ROMs folder and Games library into Retro Games settings and 1.5 is the same code offered through the store list, all on the same number. Plex Player has none and stays at 1.0 on number 1.
        Assert.Equal(("1.8", 3), seen["games"]);
        Assert.Equal(("1.0", 1), seen["plex"]);
    }

    private static string RepoRoot(string sub)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Couchbox.Launcher")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, sub);
    }
}

public class AppPieceOfferTests : SplitTestBase
{
    private CatalogApp Games(string package) => Catalog.Parse(SplitKit.CatalogJson(package)).Find("games")!;

    private static string Block(string version, int compat = 1, string? needs = null, string[]? notes = null) =>
        SplitKit.PackageBlock(version, compat, needs, "https://example.invalid/p.tar.gz", [1, 2, 3], notes);

    [Fact]
    public void A_newer_piece_that_fits_is_an_update_with_its_own_notes()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var offer = AppPackages.Evaluate(Games(Block("1.1", notes: ["New N64 controller layout"])), Split, [1], new SemVer(0, 6, 47));
        Assert.NotNull(offer);
        Assert.Equal(PackageStatus.Update, offer!.Status);
        Assert.Equal("1.1", offer.Version);
        Assert.Equal(["New N64 controller layout"], offer.Notes);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("0.9")]
    public void The_same_or_an_older_piece_is_not_offered(string version)
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        Assert.Null(AppPackages.Evaluate(Games(Block(version)), Split, [1], new SemVer(0, 6, 47)));
    }

    [Fact]
    public void A_piece_that_needs_a_newer_api_or_a_newer_couchbox_waits_for_couchbox()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        Assert.Equal(PackageStatus.NeedsCouchbox, AppPackages.Evaluate(Games(Block("1.3", compat: 2)), Split, [1], new SemVer(0, 6, 47))!.Status);
        Assert.Equal(PackageStatus.NeedsCouchbox, AppPackages.Evaluate(Games(Block("1.3", needs: "0.6.48")), Split, [1], new SemVer(0, 6, 47))!.Status);
        // Once Couchbox is new enough the same piece is a plain update.
        Assert.Equal(PackageStatus.Update, AppPackages.Evaluate(Games(Block("1.3", needs: "0.6.48")), Split, [1], new SemVer(0, 6, 48))!.Status);
    }

    [Fact]
    public void A_version_this_box_set_aside_is_not_offered_again()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        State.SetAsideNow("games", "1.1", "test", _ => { });
        Assert.Null(AppPackages.Evaluate(Games(Block("1.1")), Split, [1], new SemVer(0, 6, 47)));
        Assert.NotNull(AppPackages.Evaluate(Games(Block("1.2")), Split, [1], new SemVer(0, 6, 47)));
    }

    [Fact]
    public void A_piece_that_the_list_only_describes_without_a_download_is_never_offered()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        Assert.Null(AppPackages.Evaluate(Games(SplitKit.PackageBlock("1.1")), Split, [1], new SemVer(0, 6, 47)));
    }

    [Fact]
    public void A_bad_package_block_is_dropped_and_the_app_stays_listed()
    {
        foreach (var bad in new[]
                 {
                     "{ \"version\": \"x\", \"compat\": 1 }",
                     "{ \"version\": \"1.1\", \"compat\": 0 }",
                     "{ \"version\": \"1.1\", \"compat\": 1, \"url\": \"http://example.invalid/p.tar.gz\", \"size\": 3, \"sha256\": \"" + SplitKit.Sha([1]) + "\" }",
                     "{ \"version\": \"1.1\", \"compat\": 1, \"url\": \"https://example.invalid/p.zip\", \"size\": 3, \"sha256\": \"" + SplitKit.Sha([1]) + "\" }",
                     "{ \"version\": \"1.1\", \"compat\": 1, \"url\": \"https://example.invalid/p.tar.gz\", \"size\": 3 }",
                     "{ \"version\": \"1.1\", \"compat\": 1, \"needsCouchbox\": \"soon\" }",
                     "\"nope\"",
                 })
        {
            var app = Games(bad);
            Assert.Equal("games", app.Id);
            Assert.Null(app.Package);
        }
    }

    [Fact]
    public void An_old_reader_that_knows_nothing_of_pieces_still_reads_the_list()
    {
        // The field is new: unknown fields are ignored, so the same text without it is the same app.
        var withPiece = Games(Block("1.1"));
        var without = Catalog.Parse(SplitKit.CatalogJson(string.Empty)).Find("games")!;
        Assert.Equal(without.Name, withPiece.Name);
        Assert.Equal(without.Cores!.Sha256, withPiece.Cores!.Sha256);
    }

    [Fact]
    public void Notes_are_trimmed_to_short_plain_lines()
    {
        var many = Enumerable.Range(0, 20).Select(i => "Line " + i).ToArray();
        var app = Games(Block("1.1", notes: [.. many, new string('x', 400)]));
        Assert.Equal(12, app.Package!.NoteList.Count);
        var long1 = Games(Block("1.1", notes: [new string('x', 400)]));
        Assert.Equal(200, long1.Package!.NoteList[0].Length);
    }
}

public class CheckForUpdatesLinesTests : SplitTestBase
{
    private readonly UpdatePaths _update;

    public CheckForUpdatesLinesTests()
    {
        _update = AppUpdateKit.UpdatePaths(Tmp.FullName);
        File.WriteAllText(_update.VersionFile, "0.6.47\n");
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Builtin(Split, "plex", "Plex Player", "1.0");
        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
    }

    private UpdateService Service(string package, UpdateOffer? offer, Func<bool>? stale = null, IAppsClient? client = null, bool installed = true)
    {
        if (!installed)
        {
            InstalledStore.Write(Split, []);
        }

        var catalog = new FixedCatalogSource(SplitKit.CatalogJson(package) is var j ? Catalog.Parse(j) : Catalog.Empty);
        var supported = AppApi.Supported;
        UpdateService? service = null;
        service = new UpdateService(
            _update, new AppUpdateKit.Checker(offer), log: _ => { }, apps: client ?? new ScriptedApps(Split),
            appReport: () => AppUpdates.Report(catalog, Split, "x86_64", new AppUpdateContext(Split, service!.CurrentVersion, supported, new AppState(Split))),
            appsPoll: TimeSpan.FromMilliseconds(1), launcherStale: stale);
        return service;
    }

    private static string Piece(string version, int compat = 1, string? needs = null, params string[] notes) =>
        SplitKit.PackageBlock(version, compat, needs, "https://example.invalid/p.tar.gz", [1, 2, 3], notes);

    [Fact]
    public async Task Nothing_new_says_couchbox_and_your_apps_are_up_to_date()
    {
        var service = Service(Piece("1.0"), null);
        await service.CheckAsync();
        Assert.Equal("Couchbox and your apps are up to date.", service.Message);
        Assert.Empty(service.AppLines);
    }

    [Fact]
    public async Task Only_couchbox_changed_reports_couchbox_and_no_app_lines()
    {
        var service = Service(Piece("1.0"), AppUpdateKit.Offer("0.6.48"));
        await service.CheckAsync();
        Assert.Equal("Couchbox 0.6.48 is ready", service.Message);
        Assert.Empty(service.AppLines);
    }

    [Fact]
    public async Task Only_an_app_changed_says_couchbox_is_up_to_date_and_gives_the_apps_own_line()
    {
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), null);
        await service.CheckAsync();
        Assert.Equal("Couchbox is up to date.", service.Message);
        Assert.Equal(["Games 1.2 — New N64 controller layout"], service.AppLines);
        Assert.DoesNotContain("Couchbox 0", service.Message);
    }

    [Fact]
    public async Task Both_changed_gives_one_line_for_couchbox_and_one_for_the_app()
    {
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), AppUpdateKit.Offer("0.6.48"));
        await service.CheckAsync();
        Assert.Equal("Couchbox 0.6.48 is ready", service.Message);
        Assert.Equal(["Games 1.2 — New N64 controller layout"], service.AppLines);
    }

    [Fact]
    public async Task Several_notes_are_listed_under_the_apps_line()
    {
        var service = Service(Piece("1.2", 1, null, "First thing", "Second thing"), null);
        await service.CheckAsync();
        var row = Assert.Single(service.AppRows);
        Assert.Equal("Games 1.2", row.Line);
        Assert.Equal(["First thing", "Second thing"], row.Notes);
    }

    [Fact]
    public async Task An_app_update_that_needs_a_newer_couchbox_says_so_and_that_it_installs_right_after()
    {
        var service = Service(Piece("1.3", 2, "0.6.48"), AppUpdateKit.Offer("0.6.48"));
        await service.CheckAsync();
        Assert.Equal("Couchbox 0.6.48 is ready", service.Message);
        Assert.Equal(["Games 1.3 needs a Couchbox update first. It installs right after."], service.AppLines);
    }

    [Fact]
    public async Task An_app_update_that_needs_a_couchbox_that_is_not_out_yet_does_not_promise_one()
    {
        var service = Service(Piece("1.3", 2, "0.6.48"), null);
        await service.CheckAsync();
        Assert.Equal("Couchbox is up to date.", service.Message);
        Assert.Equal(["Games 1.3 needs a newer Couchbox than is out yet. It installs once that arrives."], service.AppLines);
    }

    [Fact]
    public async Task An_app_that_is_not_installed_never_shows_up()
    {
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), AppUpdateKit.Offer("0.6.48"), installed: false);
        await service.CheckAsync();
        Assert.Empty(service.AppLines);
        Assert.Equal("Version 0.6.48 is ready", service.Message);
    }

    [Fact]
    public async Task Check_for_updates_looks_at_the_online_app_list_and_a_list_that_cannot_be_reached_never_fails_the_check()
    {
        var calls = 0;
        UpdateService Make(Func<CancellationToken, Task> refresh) => new(
            _update, new AppUpdateKit.Checker(null), log: _ => { }, apps: new ScriptedApps(Split), refreshAppList: refresh);
        var ok = Make(_ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        await ok.CheckAsync();
        Assert.Equal(1, calls);
        Assert.Equal(UpdateState.UpToDate, ok.Status.State);

        var broken = Make(_ => throw new HttpRequestException("offline"));
        await broken.CheckAsync();
        Assert.Equal(UpdateState.UpToDate, broken.Status.State);
    }

    // ---- Update now order ----------------------------------------------------------------

    [Fact]
    public async Task Update_now_installs_the_app_first_and_asks_for_the_couchbox_update_only_after_it()
    {
        var client = new ScriptedApps(Split);
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), AppUpdateKit.Offer("0.6.48"), client: client);
        await service.CheckAsync();
        var seen = new List<string>();
        client.OnDone = () => seen.Add(File.Exists(_update.RequestFile) ? "request already" : "no request yet");
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["games"], client.Installs);
        Assert.Equal(["no request yet"], seen);
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
        // The whole box restarts for Couchbox: the launcher is not restarted on its own as well.
        Assert.Equal(0, client.Restarts);
    }

    [Fact]
    public async Task An_app_that_needs_the_newer_couchbox_is_left_for_after_the_restart()
    {
        var client = new ScriptedApps(Split);
        var service = Service(Piece("1.3", 2, "0.6.48"), AppUpdateKit.Offer("0.6.48"), client: client);
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Empty(client.Installs);
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
    }

    [Fact]
    public async Task When_only_app_screens_changed_the_launcher_restarts_and_the_box_does_not()
    {
        var client = new ScriptedApps(Split);
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), null, stale: () => true, client: client);
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["games"], client.Installs);
        Assert.False(File.Exists(_update.RequestFile));
        Assert.Equal(1, client.Restarts);
    }

    [Fact]
    public async Task A_failed_app_update_says_so_keeps_the_old_version_and_does_not_restart_anything()
    {
        var client = new ScriptedApps(Split) { JobFails = true };
        var service = Service(Piece("1.2", 1, null, "New N64 controller layout"), null, stale: () => false, client: client);
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["Games update didn't work. Kept the old version."], service.AppFailures);
        Assert.Equal(UpdateState.InstallFailed, service.Status.State);
        Assert.Equal(0, client.Restarts);
        Assert.False(File.Exists(_update.RequestFile));
    }

    [Fact]
    public async Task A_failed_app_update_does_not_hold_the_couchbox_update_back()
    {
        var client = new ScriptedApps(Split) { JobFails = true };
        var service = Service(Piece("1.2", 1, null, "x"), AppUpdateKit.Offer("0.6.48"), client: client);
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
        Assert.Single(service.AppFailures);
    }

    // ---- Overnight and Diagnostic mode ----------------------------------------------------

    [Fact]
    public async Task While_diagnostic_mode_is_on_the_automatic_updater_installs_no_app_and_after_it_goes_off_it_does()
    {
        var client = new ScriptedApps(Split);
        var catalog = new FixedCatalogSource(Catalog.Parse(SplitKit.CatalogJson(Piece("1.2", 1, null, "x"))));
        var diagnostic = true;
        var updater = new AutoAppUpdater(catalog, client, Split, () => false, () => false, "x86_64",
            context: () => new AppUpdateContext(Split, new SemVer(0, 6, 47), AppApi.Supported, new AppState(Split)),
            diagnosticOn: () => diagnostic, log: _ => { }, poll: TimeSpan.FromMilliseconds(1));
        Assert.Equal(AutoUpdateCycle.Deferred, await updater.RunCycleAsync());
        Assert.Empty(client.Installs);
        diagnostic = false;
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(["games"], client.Installs);
    }

    [Fact]
    public async Task The_automatic_updater_leaves_an_app_that_needs_a_newer_couchbox_alone_and_restarts_the_launcher_after_one_that_fits()
    {
        var client = new ScriptedApps(Split);
        var restarted = 0;
        var catalog = new FixedCatalogSource(Catalog.Parse(SplitKit.CatalogJson(Piece("1.3", 2, "0.6.48"))));
        var updater = new AutoAppUpdater(catalog, client, Split, () => false, () => false, "x86_64",
            context: () => new AppUpdateContext(Split, new SemVer(0, 6, 47), AppApi.Supported, new AppState(Split)),
            log: _ => { }, poll: TimeSpan.FromMilliseconds(1), afterUpdates: () =>
            {
                restarted++;
                return Task.CompletedTask;
            });
        Assert.Equal(AutoUpdateCycle.Nothing, await updater.RunCycleAsync());
        Assert.Empty(client.Installs);

        catalog.Catalog = Catalog.Parse(SplitKit.CatalogJson(Piece("1.3", 1, "0.6.47")));
        Assert.Equal(AutoUpdateCycle.Done, await updater.RunCycleAsync());
        Assert.Equal(["games"], client.Installs);
        Assert.Equal(1, restarted);
    }
}

/// <summary>Stands in for the network, the disk and tar when the helper installs an app piece: it really unpacks the .tar.gz it "downloads".</summary>
internal sealed class PieceSystem(byte[] download) : IAppsSystem
{
    private int _launcherPid = 700;

    public string Arch => "x86_64";

    public List<string> Calls { get; } = [];

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        // "systemctl show" (the launcher's process id) is a question, not an action: a new number after every restart of the launcher.
        if (file.EndsWith("systemctl", StringComparison.Ordinal) && args.Count > 0 && args[0] is "show" or "restart")
        {
            if (args[0] == "restart")
            {
                _launcherPid++;
            }
            else
            {
                return Task.FromResult(new CommandResult(0, _launcherPid + "\n", string.Empty));
            }
        }

        Calls.Add(Path.GetFileName(file) + " " + string.Join(' ', args.Take(1)));
        if (file.EndsWith("bsdtar", StringComparison.Ordinal))
        {
            var archive = args[args.ToList().IndexOf("-xf") + 1];
            var dir = args[args.ToList().IndexOf("-C") + 1];
            using var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, dir, overwriteFiles: true);
        }

        return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
    }

    public (long Free, long Total) DiskSpace(string path) => (100L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024);

    public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct) => Task.FromResult(true);

    public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, download);
        progress(download.Length);
        return Task.CompletedTask;
    }

    public Task<string> Sha256Async(string path, CancellationToken ct) => Task.FromResult(SplitKit.Sha(File.ReadAllBytes(path)));

    public void TouchLastInput()
    {
    }
}

public class AppPieceInstallTests : SplitTestBase
{
    private AppsCore Core(IAppsSystem system, string package)
    {
        InstalledStore.Write(Split, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var core = new AppsCore(system, Split, Catalog.Parse(SplitKit.CatalogJson(package)), new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 47));
        return core;
    }

    private static string Block(byte[] archive, string version = "1.1", int compat = 1) =>
        SplitKit.PackageBlock(version, compat, null, "https://example.invalid/p.tar.gz", archive);

    [Fact]
    public async Task A_listed_newer_piece_is_downloaded_checked_and_put_where_the_launcher_looks_with_no_emulator_step()
    {
        var archive = SplitKit.Package("games", "Retro Games", "1.1");
        var system = new PieceSystem(archive);
        var core = Core(system, Block(archive));
        var started = await core.StartInstallAsync("games");
        Assert.True(started.Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "games", "1.1", "App.dll")));
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "games", "1.1", "app.json")));
        // Only the archive tool ran: the emulator files and flatpak were left alone.
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("flatpak", StringComparison.Ordinal));
        Assert.Equal("1.1", AppPackages.BestOnDisk(Split, "games", [1])!.ToString());
    }

    [Fact]
    public async Task A_download_that_does_not_match_its_checksum_fails_and_leaves_the_old_version()
    {
        var archive = SplitKit.Package("games", "Retro Games", "1.1");
        var wrong = SplitKit.Package("games", "Retro Games", "1.1", dllOverride: Encoding.UTF8.GetBytes("different"));
        var core = Core(new PieceSystem(wrong), Block(archive));
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Equal("Retro Games update didn't work. Kept the old version.", core.Status.Message);
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.1")));
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "games", [1])!.ToString());
    }

    [Fact]
    public async Task A_piece_whose_files_do_not_match_its_manifest_is_refused_even_when_the_archive_checksum_is_right()
    {
        // A listed archive that matches its checksum but carries a tampered file: the manifest check catches it.
        var tampered = SplitKit.Package("games", "Retro Games", "1.1", dllOverride: Encoding.UTF8.GetBytes("tampered"));
        var core = Core(new PieceSystem(tampered), Block(tampered));
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.1")));
    }

    [Fact]
    public async Task A_piece_that_is_not_the_one_the_list_names_is_refused()
    {
        var other = SplitKit.Package("plex", "Plex Player", "1.1");
        var core = Core(new PieceSystem(other), Block(other));
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
    }

    [Fact]
    public async Task Offline_refuses_the_update_and_changes_nothing()
    {
        var archive = SplitKit.Package("games", "Retro Games", "1.1");
        var system = new OfflinePiece(archive);
        var core = Core(system, Block(archive));
        var result = await core.StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Offline, result.Code);
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.1")));
    }

    [Fact]
    public async Task The_two_newest_installed_versions_are_kept_and_older_ones_removed()
    {
        SplitKit.Installed(Split, "games", "Retro Games", "1.1");
        SplitKit.Installed(Split, "games", "Retro Games", "1.2");
        var archive = SplitKit.Package("games", "Retro Games", "1.3");
        var core = Core(new PieceSystem(archive), Block(archive, "1.3"));
        Assert.True((await core.StartInstallAsync("games")).Ok);
        await core.Work;
        Assert.Equal(["1.2", "1.3"], Directory.EnumerateDirectories(Path.Combine(Split.PackagesDir, "games")).Select(Path.GetFileName).Order().ToArray());
    }

    [Fact]
    public async Task A_piece_that_needs_a_newer_couchbox_is_not_installed_by_the_helper()
    {
        var archive = SplitKit.Package("games", "Retro Games", "1.3", compat: 2);
        var core = Core(new PieceSystem(archive), SplitKit.PackageBlock("1.3", 2, "0.6.48", "https://example.invalid/p.tar.gz", archive));
        // Nothing for the helper to do on this Couchbox: with the app current it just runs the ordinary job, which installs no piece.
        await core.StartInstallAsync("games");
        await core.Work;
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "games", "1.3")));
    }

    [Fact]
    public void The_helper_answers_a_restart_launcher_request_and_refuses_it_while_a_job_runs()
    {
        var core = Core(new PieceSystem([]), string.Empty);
        var first = core.RestartLauncher();
        Assert.True(first.Ok);
        Assert.False(core.RestartLauncher().Ok);
    }

    private sealed class OfflinePiece(byte[] bytes) : IAppsSystem
    {
        private readonly PieceSystem _inner = new(bytes);

        public string Arch => _inner.Arch;

        public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) => _inner.RunAsync(file, args, timeout, ct);

        public (long Free, long Total) DiskSpace(string path) => _inner.DiskSpace(path);

        public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct) => Task.FromResult(false);

        public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct) => _inner.DownloadAsync(url, destination, expectedSize, progress, ct);

        public Task<string> Sha256Async(string path, CancellationToken ct) => _inner.Sha256Async(path, ct);

        public void TouchLastInput()
        {
        }
    }
}

public class AppSplitMigrationTests : SplitTestBase
{
    [Fact]
    public void A_box_updated_from_0_6_46_keeps_its_data_places_and_records_and_has_nothing_to_download()
    {
        // The folders Retro Games and Plex keep their data in are exactly where 0.6.46 had them.
        var p = new AppsPaths();
        Assert.Equal("/var/lib/couchbox/apps/games", p.GamesDir);
        Assert.Equal("/var/lib/couchbox/apps/games/config", p.ConfigDir);
        Assert.Equal("/var/lib/couchbox/apps/games/saves", p.SavesDir);
        Assert.Equal("/var/lib/couchbox/apps/games/cores", p.CoresDir);
        Assert.Equal("/var/lib/couchbox/apps/plex-player", p.PlexDir);
        Assert.Equal("/var/lib/couchbox/apps/installed.json", p.InstalledFile);
        Assert.Equal("/usr/lib/couchbox/store/catalog.json", p.BuiltinCatalogFile);

        // A 0.6.46 install record (no piece fields) reads as before, and with the built-in pieces in the image nothing is pending.
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Builtin(Split, "plex", "Plex Player", "1.0");
        InstalledStore.Write(Split, [new InstalledApp("games", "1.22.2", "flatpak", "r", TestCatalog.Commit, TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);
        var catalog = Catalog.Parse(SplitKit.CatalogJson("{ \"version\": \"1.0\", \"compat\": 1, \"testedWith\": \"0.6.47\" }"));
        var context = new AppUpdateContext(Split, new SemVer(0, 6, 47), AppApi.Supported, new AppState(Split));
        Assert.Empty(AppUpdates.Pending(catalog, InstalledStore.Read(Split), "x86_64", context));
    }

    [Fact]
    public void The_shipped_catalogs_link_to_each_apps_pieces_for_download()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "store")))
        {
            root = root.Parent;
        }

        var builtin = File.ReadAllText(Path.Combine(root!.FullName, "image/mkosi.extra/usr/lib/couchbox/store/catalog.json"));
        Assert.Equal(builtin, File.ReadAllText(Path.Combine(root.FullName, "store/catalog.json")));
        var catalog = Catalog.Parse(builtin);
        // 0.6.54: the image carries no app copy, so the list in the image links to each app's screens (Retro Games 1.8 on shared app API 3; Plex Player 1.0 on 1).
        foreach (var (id, version, compat) in new[] { ("games", "1.8", 3), ("plex", "1.0", 1) })
        {
            var piece = catalog.Find(id)!.Package!;
            Assert.Equal(version, piece.Version);
            Assert.Equal(compat, piece.Compat);
            Assert.True(piece.Downloadable);
            Assert.StartsWith("https://github.com/007darkmatter5/Couchbox/releases/download/", piece.Url);
        }

        Assert.Null(catalog.Find("tailscale")!.Package);
    }

    [Fact]
    public void The_app_pieces_keep_the_same_addresses_the_tiles_and_pages_had()
    {
        var games = typeof(Couchbox.Launcher.Apps.RetroGamesApp).Assembly;
        var plex = typeof(Couchbox.Launcher.Apps.PlexPlayerApp).Assembly;
        static IEnumerable<string> Routes(System.Reflection.Assembly a) => a.GetTypes()
            .SelectMany(t => t.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), false).Cast<Microsoft.AspNetCore.Components.RouteAttribute>())
            .Select(r => r.Template).Order();
        Assert.Equal(["/games", "/games/box-art", "/games/controller-map", "/games/library", "/games/roms-folder", "/games/settings", "/games/systems"], Routes(games).ToArray());
        Assert.Equal(["/plex", "/plex/settings"], Routes(plex).ToArray());
        // The platform names the same addresses for its screens, so Home, Back and the PIN gates behave as before.
        var nav = new LauncherNavigation();
        Assert.Equal("games", new AppRegistry([new AppSelection("games", "Retro Games", null, AppProblem.NeedsCouchbox, [], ["/games"])], []).OwnerOf("/games/library")?.Id);
        Assert.NotNull(nav);
    }

    [Fact]
    public void Settings_never_lists_an_app_s_own_settings()
    {
        // App settings live inside the app behind the PIN: the box Settings grid has no Retro Games or Plex tile whether or not they are installed.
        foreach (var installed in new[] { true, false })
        {
            var nav = new LauncherNavigation();
            nav.SetGamesInstalled(installed);
            nav.SetPlexInstalled(installed);
            var grid = string.Join(' ', nav.Menu);
            Assert.DoesNotContain("games", grid, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("plex", grid, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>An app is built against the Couchbox that built it; it must still bind to the Couchbox that is running.</summary>
public class AppLoadContextTests
{
    [Theory]
    [InlineData("0.0.1")]
    [InlineData("1.0.0")]
    [InlineData("0.6.47")]
    [InlineData("9.9.9")]
    public void An_apps_Couchbox_reference_binds_to_the_running_Couchbox_whatever_version_it_names(string version)
    {
        var resolved = AppLoadContext.Resolve(new System.Reflection.AssemblyName("Couchbox.Launcher") { Version = Version.Parse(version) });
        Assert.Same(typeof(AppLoadContext).Assembly, resolved);
    }

    [Theory]
    [InlineData("MudBlazor")]
    [InlineData("Microsoft.AspNetCore.Components")]
    [InlineData("Couchbox.Apps.Plex")]
    public void Nothing_else_is_redirected(string name)
    {
        Assert.Null(AppLoadContext.Resolve(new System.Reflection.AssemblyName(name)));
    }

    [Fact]
    public void A_real_app_assembly_loads_into_a_context_of_its_own_and_makes_its_module()
    {
        var path = typeof(Couchbox.Launcher.Apps.PlexPlayerApp).Assembly.Location;
        var context = new AppLoadContext("test-app-load-context");
        var assembly = context.LoadFromAssemblyPath(path);
        Assert.Equal("Couchbox.Apps.Plex", assembly.GetName().Name);
        _ = assembly.GetTypes();
    }
}
