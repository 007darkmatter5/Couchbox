using System.Reflection;
using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A stand-in web part: one page that says which app version it came from.</summary>
internal sealed class FakePart(string version, bool available = true, string id = "games") : IWebPart
{
    public bool IsAvailable { get; set; } = available;

    public string AppId => id;

    public string Name => "Retro Games";

    public bool Available => IsAvailable;

    public string Version => version;

    public IReadOnlyList<string> Routes { get; } = ["/games", "/games-library"];

    public IReadOnlyList<WebTilePlace> Tiles { get; } =
    [
        new(new WebTile("games", "/games", "Retro Games", "Choose where your game files are kept"), "updates"),
        new(new WebTile("games-library", "/games-library", "Games library", "Tidy up your game files, with undo"), "background"),
    ];

    public string? PageForPost(string path) => path == "/games-library/tidy" ? "/games-library" : null;

    public void Map(WebApplication app, WebShared shared, WebPartHost host)
    {
        app.MapGet("/games-library", ctx => host.Show(ctx, "Games library", "games-library", $"<p>library page from {version}</p>"));
        app.MapPost("/games-library/tidy", ctx =>
        {
            WebPartHost.SeeOther(ctx, "/games-library");
            return Task.CompletedTask;
        });
    }
}

public class WebPartTileTests
{
    private static readonly string[] BoxOnly = ["status", "folders", "updates", "background", "controllers", "pin", "diagnostic", "notifications", "restart"];

    [Fact]
    public void An_installed_part_puts_its_tiles_in_the_places_the_old_page_had_them()
    {
        var tiles = WebSettingsGrid.Tiles([new FakePart("1.1")], controls: true);
        Assert.Equal(["status", "folders", "updates", "games", "background", "games-library", "controllers", "pin", "diagnostic", "notifications", "restart"], tiles.Select(t => t.Id));
    }

    [Fact]
    public void A_part_that_is_not_installed_shows_no_tiles()
    {
        Assert.Equal(BoxOnly, WebSettingsGrid.Tiles([new FakePart("1.1", available: false)], controls: true).Select(t => t.Id));
        Assert.Equal(BoxOnly, WebSettingsGrid.Tiles(null, controls: true).Select(t => t.Id));
        Assert.Equal(BoxOnly.Where(i => i != "controllers"), WebSettingsGrid.Tiles([], controls: false).Select(t => t.Id));
    }

    [Fact]
    public void A_tile_that_asks_for_a_place_that_is_not_there_goes_last_and_never_throws()
    {
        var part = new FakePart("1.1");
        var odd = new OddPart(part);
        var tiles = WebSettingsGrid.Tiles([odd], controls: false);
        Assert.Equal("games", tiles[^1].Id);
    }

    private sealed class OddPart(FakePart inner) : IWebPart
    {
        public string AppId => inner.AppId;

        public string Name => inner.Name;

        public bool Available => true;

        public IReadOnlyList<string> Routes => inner.Routes;

        public IReadOnlyList<WebTilePlace> Tiles => [new(inner.Tiles[0].Tile, "no-such-tile")];

        public string? PageForPost(string path) => null;

        public void Map(WebApplication app, WebShared shared, WebPartHost host)
        {
        }
    }

    [Fact]
    public void The_tile_icon_comes_with_the_tile_and_a_box_tile_keeps_its_own()
    {
        var games = new WebTile("games", "/games", "Retro Games", "x", "<circle cx=\"1\" cy=\"1\" r=\"1\"/>");
        Assert.Contains("<circle cx=\"1\" cy=\"1\" r=\"1\"/>", WebSettingsGrid.Icon(games.Id, games.IconPaths));
        Assert.Contains("M20 12a8 8 0 1 1", WebSettingsGrid.Icon("updates"));
        // Without a part, "games" is just an unknown id: the plain circle, not Retro Games' picture.
        Assert.DoesNotContain("M10 8.5v4", WebSettingsGrid.Icon("games"));
    }
}

public sealed class WebPartFriendlyPageTests : IAsyncLifetime
{
    private WebApplication? _app;
    private HttpClient _http = null!;
    private readonly FakePart _part = new("1.1");

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseSetting(Microsoft.AspNetCore.Hosting.WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0");
        _app = builder.Build();
        WebShow show = (ctx, title, active, body, status, head) =>
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/html";
            return ctx.Response.WriteAsync($"<h1>{title}</h1>{body}");
        };
        var absent = new[] { new WebAbsent("plexish", "Other App", ["/other"], "Other App needs a Couchbox update.") };
        WebParts.MapFriendly(_app, [_part], absent, show);
        _app.MapGet("/status", ctx => ctx.Response.WriteAsync("box status"));
        _part.Map(_app, null!, new WebPartHost(_ => string.Empty, show, (_, _, _) => { }));
        await _app.StartAsync();
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app!.DisposeAsync();
    }

    [Fact]
    public async Task While_installed_the_part_s_page_answers()
    {
        var reply = await _http.GetAsync("/games-library");
        Assert.Equal(System.Net.HttpStatusCode.OK, reply.StatusCode);
        Assert.Contains("library page from 1.1", await reply.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/games")]
    [InlineData("/games/roms")]
    [InlineData("/games/roms?f=x&p=ROMs")]
    [InlineData("/games-library")]
    [InlineData("/games-library/undo")]
    [InlineData("/games-library/needs/anything")]
    public async Task When_removed_the_old_addresses_show_a_friendly_page_never_an_error(string url)
    {
        _part.IsAvailable = false;
        var reply = await _http.GetAsync(url);
        var text = await reply.Content.ReadAsStringAsync();
        Assert.Equal(System.Net.HttpStatusCode.NotFound, reply.StatusCode);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Retro Games isn't installed. You can add it from the Store on the TV."), text);
        Assert.Contains("href=\"/settings\"", text);
        Assert.DoesNotContain("library page from", text);
    }

    [Fact]
    public async Task When_removed_a_form_that_was_open_goes_back_to_settings_and_changes_nothing()
    {
        _part.IsAvailable = false;
        var reply = await _http.PostAsync("/games-library/tidy", new FormUrlEncodedContent([]));
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, reply.StatusCode);
        Assert.Equal("/settings", reply.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Putting_it_back_brings_the_pages_back_and_other_pages_are_never_touched()
    {
        _part.IsAvailable = false;
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("/games-library")).StatusCode);
        Assert.Equal("box status", await _http.GetStringAsync("/status"));
        _part.IsAvailable = true;
        Assert.Equal(System.Net.HttpStatusCode.OK, (await _http.GetAsync("/games-library")).StatusCode);
        // A look-alike address is not the app's.
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("/gamesx")).StatusCode);
    }

    [Fact]
    public async Task An_app_with_no_usable_piece_says_why_in_the_family_s_words()
    {
        var reply = await _http.GetAsync("/other");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, reply.StatusCode);
        Assert.Contains("Other App needs a Couchbox update.", await reply.Content.ReadAsStringAsync());
    }
}

public class WebPartAbsentTests : SplitTestBase
{
    private static AppSelection Sel(string id, string name, AppCandidate? chosen, AppProblem problem, params string[] web) =>
        new(id, name, chosen, problem, [], ["/" + id]) { WebRoutes = web };

    [Fact]
    public void A_piece_in_use_with_a_web_part_is_not_absent()
    {
        var registry = new AppRegistry([Sel("games", "Retro Games", null, AppProblem.None)], []);
        Assert.Empty(WebParts.Absent(registry, [new FakePart("1.1")]));
    }

    [Fact]
    public void An_app_that_needs_a_couchbox_update_keeps_its_addresses_friendly()
    {
        var registry = new AppRegistry([Sel("games", "Retro Games", null, AppProblem.NeedsCouchbox)], []);
        var absent = Assert.Single(WebParts.Absent(registry, []));
        Assert.Equal("Retro Games needs a Couchbox update.", absent.Why);
        Assert.Contains("/games-library", absent.Routes);
        Assert.Contains("/games", absent.Routes);
    }

    [Fact]
    public void A_set_aside_app_says_it_cannot_start_and_a_piece_without_web_pages_says_so()
    {
        var aside = new AppRegistry([Sel("games", "Retro Games", null, AppProblem.SetAside)], []);
        Assert.Contains("can't start right now", Assert.Single(WebParts.Absent(aside, [])).Why);

        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var old = AppHost.Select(Split, State, [1], _ => { }, _ => { });
        var absent = Assert.Single(WebParts.Absent(new AppRegistry(old, []), []));
        Assert.Equal("Retro Games has no web pages in this version.", absent.Why);
    }

    [Fact]
    public void An_app_with_no_web_addresses_at_all_adds_nothing()
    {
        var registry = new AppRegistry([Sel("plex", "Plex Player", null, AppProblem.NeedsCouchbox)], []);
        Assert.Empty(WebParts.Absent(registry, []));
    }

    [Fact]
    public void The_manifest_names_the_web_addresses_and_checks_them()
    {
        var dir = SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "app.json"))).RootElement;
        var manifest = new Dictionary<string, object?>();
        foreach (var p in json.EnumerateObject())
        {
            manifest[p.Name] = p.Value.Clone();
        }

        manifest["webRoutes"] = new[] { "/games", "/games-library" };
        File.WriteAllText(Path.Combine(dir, "app.json"), JsonSerializer.Serialize(manifest));
        Assert.Equal(["/games", "/games-library"], AppManifest.Read(dir)!.WebRouteList);
        var chosen = Assert.Single(AppHost.Select(Split, State, [2], _ => { }, _ => { }));
        Assert.Equal(["/games", "/games-library"], chosen.WebRoutes);

        manifest["webRoutes"] = new[] { "/games/../x" };
        File.WriteAllText(Path.Combine(dir, "app.json"), JsonSerializer.Serialize(manifest));
        Assert.Null(AppManifest.Read(dir));
    }
}

/// <summary>Which copy of an app gives the web page its parts: the same rule as the TV screens (newer wins if it fits, else the next one).</summary>
public class WebPartFromPieceInUseTests : SplitTestBase
{
    private static readonly Assembly Here = typeof(WebPartFromPieceInUseTests).Assembly;

    /// <summary>A piece that "starts" by registering a fake web part with its own version; one that fails does so halfway.</summary>
    private sealed class PieceApp(string version, bool failsAfterRegistering = false) : ICouchboxApp
    {
        public string Id => "games";

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<IWebPart>(new FakePart(version));
            if (failsAfterRegistering)
            {
                throw new InvalidOperationException("would not start");
            }
        }
    }

    private (IReadOnlyList<AppSelection> Selections, List<IWebPart> Parts) Load(IReadOnlyCollection<int> supported, params string[] failing)
    {
        var services = new ServiceCollection();
        var selections = AppHost.Load(Split, State, supported, services, [], c =>
            (Here, new PieceApp(c.Manifest.Version, failing.Contains(c.Manifest.Version))), _ => { });
        return (selections, services.BuildServiceProvider().GetServices<IWebPart>().ToList());
    }

    private static string VersionOf(IWebPart part) => ((FakePart)part).Version;

    [Fact]
    public void A_newer_installed_piece_gives_the_web_page_its_new_parts_without_any_couchbox_change()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 2);
        var (selections, parts) = Load([1, 2]);
        Assert.Equal("1.2", Assert.Single(selections).Version);
        Assert.Equal("1.2", VersionOf(Assert.Single(parts)));
    }

    [Fact]
    public void A_newer_built_in_piece_wins_over_an_older_installed_one_after_a_couchbox_update()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.3", compat: 2);
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 2);
        Assert.Equal("1.3", VersionOf(Assert.Single(Load([1, 2]).Parts)));
    }

    [Fact]
    public void A_piece_for_a_newer_api_than_this_couchbox_runs_is_never_used_and_the_built_in_one_is()
    {
        // An older Couchbox (API 1 only): the installed 1.2 asks for number 2, so the image's 1.0 gives the page.
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 2);
        var (selections, parts) = Load([1]);
        Assert.Equal("1.0", Assert.Single(selections).Version);
        Assert.Equal("1.0", VersionOf(Assert.Single(parts)));
    }

    [Fact]
    public void A_piece_that_fails_halfway_leaves_no_web_part_behind_and_the_next_copy_is_used()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 2);
        var (selections, parts) = Load([1, 2], failing: "1.2");
        Assert.Equal("1.1", Assert.Single(selections).Version);
        Assert.Equal("1.1", VersionOf(Assert.Single(parts)));
        Assert.True(State.IsSetAside("games", "1.2"));
    }

    [Fact]
    public void A_damaged_installed_piece_is_set_aside_and_the_web_page_is_not_broken()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.1", compat: 2);
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 2, damaged: true);
        Assert.Equal("1.1", VersionOf(Assert.Single(Load([1, 2]).Parts)));
    }

    [Fact]
    public void With_no_piece_that_fits_there_is_no_part_and_the_addresses_say_so()
    {
        SplitKit.Installed(Split, "games", "Retro Games", "1.2", compat: 3);
        var (selections, parts) = Load([1, 2]);
        Assert.Empty(parts);
        Assert.Equal(AppProblem.NeedsCouchbox, Assert.Single(selections).Problem);
        var absent = Assert.Single(WebParts.Absent(new AppRegistry(selections, []), parts));
        Assert.Equal("Retro Games needs a Couchbox update.", absent.Why);
    }
}

/// <summary>The compatibility number: 0.6.48 runs 2 and 1; 0.6.47 (1 only) never runs a piece built for the web split.</summary>
public class WebSplitCompatibilityTests : SplitTestBase
{
    [Fact]
    public void Couchbox_0_6_50_runs_the_new_number_and_the_previous_ones()
    {
        Assert.Equal(3, AppApi.Current);
        Assert.Contains(1, AppApi.Supported);
        Assert.Contains(2, AppApi.Supported);
        Assert.Contains(3, AppApi.Supported);
    }

    [Fact]
    public void An_older_couchbox_keeps_its_built_in_retro_games_when_a_web_split_piece_is_installed()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        SplitKit.Installed(Split, "games", "Retro Games", "1.1", compat: 2);
        var chosen = Assert.Single(AppHost.Select(Split, State, [1], _ => { }, _ => { }));
        Assert.Equal("1.0", chosen.Version);
        Assert.True(chosen.UsingBuiltIn);
    }

    [Fact]
    public void An_older_couchbox_offers_a_web_split_piece_as_needing_a_couchbox_update_first()
    {
        SplitKit.Builtin(Split, "games", "Retro Games", "1.0");
        var feed = Catalog.Parse(SplitKit.CatalogJson(SplitKit.PackageBlock("1.2", 2, "0.6.48", "https://example.invalid/p.tar.gz", [1, 2, 3], ["New systems"]))).Find("games")!;
        var offer = AppPackages.Evaluate(feed, Split, [1], new SemVer(0, 6, 47))!;
        Assert.Equal(PackageStatus.NeedsCouchbox, offer.Status);
        Assert.Equal("0.6.48", offer.NeedsCouchbox);
        // Once Couchbox is 0.6.48 the very same piece is a plain update.
        Assert.Equal(PackageStatus.Update, AppPackages.Evaluate(feed, Split, [1, 2], new SemVer(0, 6, 48))!.Status);
    }

    [Fact]
    public void Plex_Player_has_no_web_part_and_stays_on_number_one()
    {
        var services = new ServiceCollection();
        new PlexPlayerApp().ConfigureServices(services);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IWebPart));
    }

    [Fact]
    public void Retro_Games_registers_its_web_part_with_its_two_tiles_and_addresses()
    {
        var services = new ServiceCollection();
        new RetroGamesApp().ConfigureServices(services);
        var d = Assert.Single(services, x => x.ServiceType == typeof(IWebPart));
        Assert.NotNull(d.ImplementationFactory);
        Assert.Equal(["games", "games-library"], new Couchbox.Launcher.Web.RetroGamesWebPart(null!, () => null!, null!).Tiles.Select(t => t.Tile.Id));
        Assert.Equal(["/games", "/games-library"], new Couchbox.Launcher.Web.RetroGamesWebPart(null!, () => null!, null!).Routes);
    }
}

/// <summary>A box coming from 0.6.47 keeps what it has: the same files in the same places, read by the moved code.</summary>
public class WebSplitMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-websplit-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void The_library_files_are_where_0_6_47_kept_them()
    {
        var p = new GamesPaths();
        Assert.Equal("/var/lib/couchbox/apps/games/config/tidy.json", p.TidyFile);
        Assert.EndsWith("/identified.json", p.IdentifiedFile);
        Assert.Equal("/var/lib/couchbox/apps/games/tidy/identified.json", p.IdentifiedFile);
    }

    [Fact]
    public void Tidy_choices_and_identified_games_written_by_0_6_47_are_read_unchanged()
    {
        var games = new GamesPaths { ConfigDir = Path.Combine(_dir, "config"), TidyDir = Path.Combine(_dir, "tidy") };
        Directory.CreateDirectory(games.TidyDir);
        Directory.CreateDirectory(games.ConfigDir);
        File.WriteAllText(games.TidyFile, "{\"style\":\"esde\",\"preferCompressed\":false}");
        File.WriteAllText(games.IdentifiedFile, "[{\"size\":40976,\"crc\":\"9EE1B2D3\",\"system\":\"nes\",\"name\":\"Example Game (USA)\"}]");

        var settings = new TidySettingsStore(games).Load();
        Assert.Equal(TidyStyle.EsDe, settings.Style);
        Assert.False(settings.PreferCompressed);
        var known = Assert.Single(new IdentifiedStore(games).Load());
        Assert.Equal(("nes", "Example Game (USA)"), (known.System, known.Name));
        Assert.NotNull(new IdentifiedStore(games).Find(40976, "9ee1b2d3"));

        // Nothing is rewritten just by starting: the bytes are exactly what 0.6.47 left.
        Assert.Equal("{\"style\":\"esde\",\"preferCompressed\":false}", File.ReadAllText(games.TidyFile));
    }

    [Fact]
    public void The_systems_tidy_up_knows_are_NES_SNES_Nintendo_64_and_GameCube_in_that_order()
    {
        Assert.Equal([("nes", "NES"), ("snes", "SNES"), ("n64", "Nintendo 64"), ("gc", "GameCube")], GameTidyService.IdentifySystems);
        Assert.NotNull(GameLists.For("nes"));
        Assert.NotNull(GameLists.For("snes"));
        Assert.NotNull(GameLists.For("n64"));
        Assert.NotNull(GameLists.For("gc"));
        Assert.Null(GameLists.For("genesis"));
        // 0.6.50: the arcade list moved into the Retro Games piece with the library scan that uses it.
        Assert.True(ArcadeLists.Arcade.Count > 1000);
        Assert.Contains("GameLists.arcade.txt.gz", typeof(RetroGamesApp).Assembly.GetManifestResourceNames());
        Assert.DoesNotContain("GameLists.arcade.txt.gz", typeof(AppHost).Assembly.GetManifestResourceNames());
        Assert.Contains("GameLists.nes.txt.gz", typeof(RetroGamesApp).Assembly.GetManifestResourceNames());
        Assert.Contains("GameLists.snes.txt.gz", typeof(RetroGamesApp).Assembly.GetManifestResourceNames());
    }

    [Fact]
    public void The_tidy_code_and_the_web_pages_are_in_the_retro_games_piece_not_in_couchbox()
    {
        var piece = typeof(RetroGamesApp).Assembly;
        var couchbox = typeof(AppHost).Assembly;
        foreach (var name in new[] { "Couchbox.Launcher.Apps.GameTidyService", "Couchbox.Launcher.Apps.TidyJobs", "Couchbox.Launcher.Apps.TidyPlanner", "Couchbox.Launcher.Web.WebGamesLibrary", "Couchbox.Launcher.Web.WebRomsFolder", "Couchbox.Launcher.Web.RetroGamesWebPart", "Couchbox.Launcher.Web.WebLeaveGame" })
        {
            Assert.NotNull(piece.GetType(name));
            Assert.Null(couchbox.GetType(name));
        }

        // What the shared game session needs stays with Couchbox; the scan helpers (walker, names, arcade set) moved with the library scan in 0.6.50.
        foreach (var name in new[] { "Couchbox.Launcher.Apps.TidyGate", "Couchbox.Launcher.Apps.TidyNames" })
        {
            Assert.NotNull(couchbox.GetType(name));
        }

        foreach (var name in new[] { "Couchbox.Launcher.Apps.TidyWalker", "Couchbox.Launcher.Apps.ArcadeSet" })
        {
            Assert.NotNull(piece.GetType(name));
            Assert.Null(couchbox.GetType(name));
        }
    }
}

public class WebSplitReleaseTests
{
    private static string Repo(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "build.sh")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, relative));
    }

    [Fact]
    public void The_0_6_48_release_has_short_notes_that_say_only_what_changed_and_a_readme_section()
    {
        var lines = Repo("whats-new/0.6.48.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 1, 4);
        foreach (var line in lines)
        {
            Assert.StartsWith("- ", line);
            Assert.InRange(line.Length, 10, 200);
            foreach (var word in new[] { "still", "no change", "unchanged", "nothing else", "same as before" })
            {
                Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Contains("## The apps' own web pages (0.6.48)", Repo("README.md"));
    }

    [Fact]
    public void The_retro_games_piece_is_1_5_on_api_3_and_lists_its_web_addresses()
    {
        using var doc = JsonDocument.Parse(Repo("src/Couchbox.Apps.RetroGames/app.src.json"));
        Assert.Equal("1.8", doc.RootElement.GetProperty("version").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("compat").GetInt32());
        Assert.Equal(["/games", "/games-library"], doc.RootElement.GetProperty("webRoutes").EnumerateArray().Select(e => e.GetString()).ToArray());
        using var plex = JsonDocument.Parse(Repo("src/Couchbox.Apps.Plex/app.src.json"));
        Assert.Equal("1.0", plex.RootElement.GetProperty("version").GetString());
        Assert.Equal(1, plex.RootElement.GetProperty("compat").GetInt32());
        Assert.False(plex.RootElement.TryGetProperty("webRoutes", out _));
        Assert.Contains("\"webRoutes\"", Repo("scripts/build-apps.py"));
    }

    [Fact]
    public void The_public_files_name_no_hosts_addresses_or_keys()
    {
        foreach (var file in new[] { "whats-new/0.6.48.md", "tests/Couchbox.Tests/WebSplitTests.cs", "src/Couchbox.Launcher/Web/WebParts.cs", "src/Couchbox.Apps.RetroGames/Web/RetroGamesWebPart.cs" })
        {
            var text = Repo(file);
            Assert.DoesNotMatch(@"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b", text.Replace("0.6.48", string.Empty).Replace("127.0.0.1", string.Empty));
            Assert.DoesNotContain("BEGIN " + "PRIVATE KEY", text);
            Assert.DoesNotContain("tail" + "scale.net", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
