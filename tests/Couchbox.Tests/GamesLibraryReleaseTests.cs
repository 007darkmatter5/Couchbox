using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>0.6.28 as shipped: the version, the notes, the README, and the Diagnostic mode banner over a Home picture.</summary>
public sealed class GamesLibraryReleaseTests
{
    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void The_image_version_is_0_6_29()
    {
        Assert.Contains("ImageVersion=0.6.39", Repo("image/mkosi.conf"));
    }

    [Fact]
    public void The_notes_are_plain_bullets_of_what_changed_and_none_is_cut_at_the_limit()
    {
        var lines = Repo("whats-new/0.6.28.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 1, 12);
        Assert.All(lines, l =>
        {
            Assert.StartsWith("- ", l);
            Assert.True(l.TrimEnd('\r')[2..].Length <= UpdateList.MaxNoteChars, l);
            Assert.DoesNotContain("**", l);
            Assert.DoesNotContain("did not change", l, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("nothing else", l, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("everything else", l, StringComparison.OrdinalIgnoreCase);
        });
        var all = string.Join('\n', lines);
        foreach (var word in new[] { "Games library", "Tidy up my library", "preview", "undo", "Saves and box art", ".7z", ".zip", "Needs attention", "Identify", "Arcade", "Import", "Diagnostic mode" })
        {
            Assert.Contains(word, all, StringComparison.OrdinalIgnoreCase);
        }

        // Plain words for the family: none of the engineer words.
        foreach (var word in new[] { "CRC", "DAT", "core", "romset" })
        {
            Assert.DoesNotMatch($@"\b{word}\b", all);
        }
    }

    [Fact]
    public void The_README_has_the_Games_library_section()
    {
        var readme = Repo("README.md");
        Assert.Contains("## Games library (0.6.28)", readme);
        Assert.Contains("/games-library", readme);
        Assert.Contains("The games on the box itself can't be tidied.", readme);
    }

    // ---- the banner ----

    private static string Rule(string css, string selector)
    {
        var at = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(at >= 0, selector);
        var rule = css[at..];
        return rule[..rule.IndexOf('}')];
    }

    [Fact]
    public void The_banner_rule_is_positioned_with_a_z_index_above_the_stage_and_the_picture()
    {
        var css = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));
        var banner = Rule(css, ".remote-banner");
        Assert.Contains("position: relative;", banner);
        var z = System.Text.RegularExpressions.Regex.Match(banner, @"z-index:\s*(-?\d+);");
        Assert.True(z.Success);
        var bannerZ = int.Parse(z.Groups[1].Value);

        // The stage is its own stacking context with no z-index of its own (layer 0); the picture and its veil sit inside it.
        var stage = Rule(css, ".stage");
        Assert.Contains("isolation: isolate;", stage);
        Assert.DoesNotContain("z-index:", stage);
        Assert.True(bannerZ > 0);
        Assert.True(bannerZ > int.Parse(System.Text.RegularExpressions.Regex.Match(Rule(css, ".look-bg"), @"z-index:\s*(-?\d+);").Groups[1].Value));
        Assert.True(bannerZ > int.Parse(System.Text.RegularExpressions.Regex.Match(Rule(css, ".look-shade"), @"z-index:\s*(-?\d+);").Groups[1].Value));

        // It still takes its own height out of the stage, and the corner marks are untouched.
        Assert.Contains("height: var(--remote-banner-h);", banner);
        Assert.Contains("min-height: calc(100vh - var(--remote-banner-h));", Rule(css, ".remote-banner ~ .stage"));
        Assert.Contains("position: fixed;", Rule(css, ".home-mark"));
        Assert.Contains("position: fixed;", Rule(css, ".home-credit"));
        Assert.DoesNotContain("z-index:", Rule(css, ".home-mark"));
        Assert.DoesNotContain("z-index:", Rule(css, ".home-credit"));
    }

    private sealed class HomeWithBanner : TestContext
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-banner-" + Guid.NewGuid().ToString("N"));
        private readonly RemotePaths _paths;

        public HomeWithBanner()
        {
            JSInterop.Mode = JSRuntimeMode.Loose;
            Services.AddMudServices();
            Services.AddScoped<LauncherNavigation>();
            Directory.CreateDirectory(_dir);
            _paths = new RemotePaths { RunDir = Path.Combine(_dir, "run"), StatusDir = Path.Combine(_dir, "status") };
            Services.AddSingleton(new RemoteMode(_paths, () => Now));
            Store = HomeTestServices.Add(Services, Path.Combine(_dir, "home"));
        }

        public LookStore Store { get; }

        public void SetDiagnostic(bool on)
        {
            Directory.CreateDirectory(_paths.StatusDir);
            File.WriteAllText(_paths.StatusFile, on ? $"{{\"on\":true,\"until\":{Now.ToUnixTimeSeconds() + 7200},\"ip\":\"192.168.1.20\"}}" : "{\"on\":false,\"until\":0,\"ip\":\"\"}");
        }

        public IRenderedComponent<MainLayout> RenderHome()
        {
            Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/");
            return RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
            {
                b.OpenComponent<Home>(0);
                b.CloseComponent();
            })));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }
    }

    [Fact]
    public async Task Home_shows_the_banner_while_Diagnostic_mode_is_on_even_with_a_background_picture_and_not_when_it_is_off()
    {
        using var ctx = new HomeWithBanner();
        Assert.Equal(LookFailure.None, await ctx.Store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(10, 120, 200))));

        ctx.SetDiagnostic(true);
        var on = ctx.RenderHome();
        Assert.Contains("Diagnostic mode is on", on.Find(".remote-banner").TextContent);
        Assert.Single(on.FindAll("img.look-bg"));
        // The banner comes before the stage (so it takes its own height), and the tiles and corner marks are inside the stage.
        var markup = on.Markup;
        Assert.True(markup.IndexOf("remote-banner", StringComparison.Ordinal) < markup.IndexOf("class=\"stage\"", StringComparison.Ordinal));
        Assert.Single(on.FindAll(".stage .tiles"));
        Assert.Single(on.FindAll(".stage .home-mark"));

    }

    [Fact]
    public async Task Home_shows_no_banner_when_Diagnostic_mode_is_off_even_with_a_picture()
    {
        using var ctx = new HomeWithBanner();
        Assert.Equal(LookFailure.None, await ctx.Store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(10, 120, 200))));
        ctx.SetDiagnostic(false);
        var off = ctx.RenderHome();
        Assert.Empty(off.FindAll(".remote-banner"));
        Assert.Single(off.FindAll("img.look-bg"));
    }

    [Fact]
    public void Home_without_a_picture_shows_the_banner_too()
    {
        using var ctx = new HomeWithBanner();
        ctx.SetDiagnostic(true);
        var layout = ctx.RenderHome();
        Assert.Single(layout.FindAll(".remote-banner"));
        Assert.Empty(layout.FindAll("img.look-bg"));
    }
}
