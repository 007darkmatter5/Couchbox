using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class LauncherUiTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-launcher-ui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav) Render()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Couchbox.Tests.Look.HomeTestServices.Add(Services, _tmp.FullName);
        var nav = Services.GetRequiredService<FakeNavigationManager>();
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Home>(0);
                b.CloseComponent();
            })));
        return (layout, nav);
    }

    [Fact]
    public async Task Arrow_right_moves_the_highlight_to_settings()
    {
        var (layout, _) = Render();
        Assert.Contains("focused", layout.FindAll(".tile")[0].ClassList);

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false));

        Assert.DoesNotContain("focused", layout.FindAll(".tile")[0].ClassList);
        Assert.Contains("focused", layout.FindAll(".tile")[1].ClassList);
    }

    [Fact]
    public async Task Enter_opens_the_highlighted_tile_and_dom_focus_follows_it()
    {
        var (layout, nav) = Render();

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false));
        // First focus call is the initial Status tile; the last must be a different element (Settings).
        var focusTargets = JSInterop.Invocations
            .Where(i => i.Identifier.Contains("focus"))
            .Select(i => ((ElementReference)i.Arguments[0]!).Id)
            .ToList();
        Assert.True(focusTargets.Count >= 2);
        Assert.NotEqual(focusTargets.First(), focusTargets.Last());

        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        Assert.EndsWith("/settings", nav.Uri);
    }

    [Fact]
    public void Clicking_a_tile_opens_it()
    {
        var (layout, nav) = Render();

        layout.FindAll(".tile")[1].Click();

        Assert.EndsWith("/settings", nav.Uri);
    }
}
