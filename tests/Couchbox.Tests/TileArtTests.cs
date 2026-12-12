using System.Xml.Linq;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.41: the tile pictures, how a tile id picks its art, the catalog "tile" hints, and the Home markup.</summary>
public class TileArtFileTests
{
    private static string TilesDir => Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/img/tiles");

    public static TheoryData<string> Ids => new() { "store", "plex", "games", "settings" };

    [Theory]
    [MemberData(nameof(Ids))]
    public void Each_built_in_tile_has_a_small_plain_16_by_9_svg(string id)
    {
        var path = Path.Combine(TilesDir, id + ".svg");
        Assert.True(File.Exists(path), path);
        Assert.True(new FileInfo(path).Length < 20 * 1024);
        var text = File.ReadAllText(path);
        var root = XDocument.Parse(text).Root!;
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("0 0 640 360", (string?)root.Attribute("viewBox"));

        var names = root.DescendantsAndSelf().Select(e => e.Name.LocalName).ToHashSet();
        Assert.DoesNotContain("text", names);
        Assert.DoesNotContain("script", names);
        Assert.DoesNotContain("filter", names);
        Assert.DoesNotContain("image", names);
        Assert.DoesNotContain("foreignObject", names);
        Assert.DoesNotContain("style", names);

        // Only references inside the file (url(#x), href="#x") are allowed.
        var hrefs = root.DescendantsAndSelf().Attributes().Where(a => a.Name.LocalName == "href").Select(a => a.Value);
        Assert.All(hrefs, h => Assert.StartsWith("#", h));
        Assert.DoesNotContain("http://", text.Replace("http://www.w3.org/2000/svg", string.Empty));
        Assert.DoesNotContain("https://", text);
        Assert.DoesNotContain("data:", text);
        Assert.DoesNotContain("plex", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nintendo", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_built_in_id_has_a_file_and_the_other_way_round()
    {
        var files = Directory.GetFiles(TilesDir, "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)!).Order().ToList();
        Assert.Equal(TileArtResolver.BuiltInIds.Order(), files);
    }
}

public class TileArtResolverTests
{
    private static Catalog Parse(string tile) => Catalog.Parse(
        "{\"version\":1,\"apps\":[{\"id\":\"plain\",\"name\":\"Plain\",\"short\":\"s\",\"kind\":\"flatpak\",\"architectures\":[\"x86_64\"]," +
        "\"flatpak\":{\"ref\":\"app/org.example.Plain/x86_64/stable\",\"appId\":\"org.example.Plain\",\"remote\":\"flathub\",\"commit\":\"" + new string('a', 64) + "\"}" +
        tile + "}]}");

    [Theory]
    [InlineData("store")]
    [InlineData("plex")]
    [InlineData("games")]
    [InlineData("settings")]
    public void A_built_in_id_uses_its_bundled_picture(string id)
    {
        var spec = TileArtResolver.Resolve(id);
        Assert.Equal($"/img/tiles/{id}.svg", spec.ImageUrl);
        // Even a catalog entry with hints does not change a built-in tile.
        Assert.Equal($"/img/tiles/{id}.svg", TileArtResolver.Resolve(id, new CatalogApp(id, "x", "s", "flatpak", [], null, null, 0, null, null, null, null, Tile: new CatalogTile("#112233", "star"))).ImageUrl);
    }

    [Fact]
    public void Catalog_hints_draw_the_tile_of_an_unknown_id()
    {
        var app = Parse(",\"tile\":{\"accent\":\"#AABB33\",\"icon\":\"film\"}").Find("plain")!;
        var spec = TileArtResolver.Resolve("plain", app);
        Assert.Null(spec.ImageUrl);
        Assert.Equal("#aabb33", spec.Accent);
        Assert.Equal("film", spec.Icon);
    }

    [Fact]
    public void The_tile_object_round_trips_through_the_catalog()
    {
        var app = Parse(",\"tile\":{\"accent\":\"#112233\",\"icon\":\"bolt\",\"future\":1}").Find("plain")!;
        Assert.Equal(new CatalogTile("#112233", "bolt"), app.Tile);
    }

    [Theory]
    [InlineData(",\"tile\":{\"accent\":\"red\",\"icon\":\"play\"}", null, "play")]
    [InlineData(",\"tile\":{\"accent\":\"#12345\",\"icon\":\"play\"}", null, "play")]
    [InlineData(",\"tile\":{\"accent\":\"#123456\",\"icon\":\"rocket\"}", "#123456", null)]
    [InlineData(",\"tile\":{\"accent\":5,\"icon\":[]}", null, null)]
    [InlineData(",\"tile\":\"nope\"", null, null)]
    [InlineData(",\"tile\":null", null, null)]
    [InlineData("", null, null)]
    public void A_bad_tile_hint_never_drops_the_app(string tile, string? accent, string? icon)
    {
        var catalog = Parse(tile);
        var app = Assert.Single(catalog.Apps);
        Assert.Equal("plain", app.Id);
        if (accent is null && icon is null)
        {
            Assert.Null(app.Tile);
        }
        else
        {
            Assert.Equal(new CatalogTile(accent, icon), app.Tile);
        }

        // A tile with a bad half still resolves: the valid half is used, the rest is generic.
        var spec = TileArtResolver.Resolve("plain", app);
        Assert.Null(spec.ImageUrl);
        Assert.True(TileArtResolver.IsAccent(spec.Accent));
        Assert.True(spec.Icon == TileArtResolver.GenericIcon || TileArtResolver.IsIcon(spec.Icon));
        if (accent is not null)
        {
            Assert.Equal(accent, spec.Accent);
        }
    }

    [Fact]
    public void An_unknown_id_without_a_catalog_entry_gets_a_generic_tile_that_is_the_same_every_time()
    {
        var a = TileArtResolver.Resolve("some-app");
        Assert.Null(a.ImageUrl);
        Assert.Equal(TileArtResolver.GenericIcon, a.Icon);
        Assert.True(TileArtResolver.IsAccent(a.Accent));
        Assert.Equal(a, TileArtResolver.Resolve("some-app"));

        // Different ids spread over several colours.
        var colours = Enumerable.Range(0, 40).Select(i => TileArtResolver.Resolve("app-" + i).Accent).Distinct().ToList();
        Assert.True(colours.Count >= 4, string.Join(",", colours));
    }

    [Fact]
    public void The_hash_is_stable()
    {
        // FNV-1a of "a" (a fixed value: a colour must never change between runs or releases).
        Assert.Equal(0xE40C292Cu, TileArtResolver.Hash("a"));
    }

    [Fact]
    public void Shade_mixes_toward_white_and_black()
    {
        Assert.Equal("#ffffff", TileArtResolver.Shade("#102030", 1));
        Assert.Equal("#000000", TileArtResolver.Shade("#102030", -1));
        Assert.Equal("#102030", TileArtResolver.Shade("#102030", 0));
    }

    [Fact]
    public void The_shipped_catalog_still_lists_every_app()
    {
        var path = Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json");
        Assert.NotEmpty(Catalog.Load(path).Apps);
    }
}

public class TileArtComponentTests : TestContext
{
    [Theory]
    [InlineData("store")]
    [InlineData("settings")]
    public void A_built_in_tile_renders_its_picture_as_a_plain_img(string id)
    {
        var img = RenderComponent<TileArt>(p => p.Add(c => c.Id, id)).Find("img.tile-art");
        Assert.Equal($"/img/tiles/{id}.svg", img.GetAttribute("src"));
        Assert.Equal(string.Empty, img.GetAttribute("alt"));
        Assert.Equal("false", img.GetAttribute("draggable"));
        Assert.Equal("eager", img.GetAttribute("loading"));
    }

    [Fact]
    public void A_tile_without_a_bundled_picture_is_drawn_inline_without_any_network_reference()
    {
        var generic = RenderComponent<TileArt>(p => p.Add(c => c.Id, "mystery")).Markup;
        Assert.Contains("<svg", generic);
        Assert.DoesNotContain("<img", generic);
        Assert.DoesNotContain("http", generic.Replace("http://www.w3.org/2000/svg", string.Empty));

        foreach (var icon in TileArtResolver.IconNames)
        {
            var app = new CatalogApp("hinted", "Hinted", "s", "flatpak", [], null, null, 0, null, null, null, null, Tile: new CatalogTile("#336699", icon));
            var markup = RenderComponent<TileArt>(p => p.Add(c => c.Id, "hinted").Add(c => c.App, app)).Markup;
            Assert.Contains("#336699", markup);
            Assert.DoesNotContain("<text", markup);
            Assert.NotEqual(generic, markup);
        }
    }
}

public class TileArtHomeTests : PlayerTestBase
{
    private readonly TestContext _ctx = new();

    private IRenderedComponent<MainLayout> RenderHome(bool installed)
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var paths = new AppsPaths { AppsDir = Apps.AppsDir, DataDir = Tmp.FullName, RunDir = Path.Combine(Tmp.FullName, "run") };
        Directory.CreateDirectory(paths.AppsDir);
        if (installed)
        {
            InstalledStore.Write(paths, [new InstalledApp("games", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
        }

        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        var folders = new MockFolderClient();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        _ctx.Services.AddSingleton(paths);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(TestCatalog.Build()));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _ctx.Services.AddSingleton<IFolderClient>(folders);
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(new GameLibrary(folders, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games, () => TestCatalog.Build().Find("games")!.GameSystems));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/");
        return _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (Microsoft.AspNetCore.Components.RenderFragment)(b =>
            {
                b.OpenComponent<Home>(0);
                b.CloseComponent();
            })));
    }

    [Fact]
    public void Every_home_tile_has_a_picture_and_its_label_and_the_first_one_has_focus()
    {
        var tiles = RenderHome(installed: true).FindAll(".tile");
        Assert.Equal(["Store", "Retro Games", "Settings"], tiles.Select(t => t.TextContent.Trim()));
        Assert.Equal(["/img/tiles/store.svg", "/img/tiles/games.svg", "/img/tiles/settings.svg"],
            tiles.Select(t => t.QuerySelector("img.tile-art")!.GetAttribute("src")));
        Assert.Contains("focused", tiles[0].ClassList);
        Assert.DoesNotContain("focused", tiles[1].ClassList);
    }

    [Fact]
    public void The_css_dims_unfocused_tiles_with_an_overlay_and_keeps_the_focus_ring()
    {
        var css = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));
        Assert.Contains(".tile::before", css);
        Assert.Contains(".tile.focused::before", css);
        Assert.Contains(".tile::after", css);
        Assert.Contains("object-fit: cover", css[css.IndexOf(".tile .tile-art", StringComparison.Ordinal)..]);
        var focused = css[css.IndexOf(".tile.focused {", StringComparison.Ordinal)..];
        focused = focused[..focused.IndexOf('}')];
        Assert.Contains("var(--focus-ring-tile) #8eb6ff", focused);
        Assert.Contains("transform: scale(var(--focus-scale))", focused);
    }
}
