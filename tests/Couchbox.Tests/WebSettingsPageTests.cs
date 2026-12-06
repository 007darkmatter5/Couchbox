using Bunit;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Web settings page on the TV, rendered.</summary>
public class WebSettingsPageTests : TestContext
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-webpage-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    [Fact]
    public async Task The_page_shows_turn_on_while_off_and_the_addresses_and_code_while_on()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        var door = new FakeDoor();
        var web = new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") }, pin, door, port: 8099, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox3"));
        Services.AddSingleton(web);

        var page = RenderComponent<SettingsWeb>();
        Assert.Contains("Web settings", page.Markup);
        Assert.Equal("Turn on", page.Find(".setting-button").TextContent.Trim());
        Assert.DoesNotContain("couchbox.local", page.Markup);

        await web.TurnOnAsync();
        page.WaitForAssertion(() => Assert.Contains("http://couchbox3.local", page.Markup));
        Assert.Contains("http://192.168.1.50", page.Markup);
        Assert.Contains(web.Code.Current().Code, page.Find(".web-code").TextContent);
        Assert.Equal("Turn off", page.Find(".setting-button").TextContent.Trim());

        await web.TurnOffAsync();
        page.WaitForAssertion(() => Assert.Equal("Turn on", page.Find(".setting-button").TextContent.Trim()));
    }
}
