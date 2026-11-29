using Couchbox.Launcher.Settings;
using Couchbox.Launcher.Themes;
using Xunit;

namespace Couchbox.Tests;

public class ThemeChoiceTests
{
    [Fact]
    public void A_missing_file_means_the_tv_theme_and_a_saved_id_comes_back()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-theme-" + Guid.NewGuid().ToString("N"));
        var choice = new ThemeChoice(path);
        Assert.Equal("", choice.Read());
        var catalog = new ThemeCatalog();
        catalog.Select(choice.Read());
        Assert.Equal("tv", catalog.Active.Id);

        choice.Write("lcars");
        catalog.Select(choice.Read());
        Assert.Equal("lcars", catalog.Active.Id);
        Assert.Equal("LCARS", catalog.Active.DisplayName);

        catalog.Select("nope");
        Assert.Equal("tv", catalog.Active.Id);
    }

    [Fact]
    public void Registering_a_package_adds_it_without_replacing_the_built_in_looks()
    {
        var catalog = new ThemeCatalog();
        var before = catalog.All.Select(theme => theme.Id).ToArray();
        ThemeRegistry.Register(LcarsTheme.Create());
        Assert.Equal(["tv", "lcars"], catalog.All.Select(theme => theme.Id).Take(2));
        Assert.Contains("tv", before);
        Assert.Contains("lcars", before);
    }
}
