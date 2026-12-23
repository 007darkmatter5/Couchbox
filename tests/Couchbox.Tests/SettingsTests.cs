using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class SettingsTests : TestContext
{
    private sealed class FakeChecker : IUpdateChecker
    {
        public int Calls { get; private set; }

        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation)
        {
            Calls++;
            return Task.FromResult<UpdateOffer?>(null);
        }
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-settings-");
    private readonly FakeChecker _checker = new();
    private UpdatePaths _paths = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav, LauncherNavigation tiles) RenderSettings()
    {
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(_paths.VersionFile, "0.2.0\n");

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(new UpdateService(_paths, _checker));

        // Arrive the way a person does: highlight Settings on the tiles and press Enter.
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Right);
        tiles.Apply(NavCommand.Select);
        // The Settings menu opens first; Updates is its first entry.
        tiles.Apply(NavCommand.Select);
        var nav = Services.GetRequiredService<FakeNavigationManager>();
        nav.NavigateTo("/settings/updates");

        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsUpdates>(0);
                b.CloseComponent();
            })));
        return (layout, nav, tiles);
    }

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    [Fact]
    public void Shows_the_version_and_both_buttons_with_the_first_highlighted()
    {
        var (layout, _, _) = RenderSettings();

        Assert.Contains("Version 0.2.0", layout.Find(".settings-version").TextContent);
        var buttons = layout.FindAll(".setting-button");
        Assert.Equal(
            new[] { "Check for updates", "Update now", "Include beta apps: Off" },
            buttons.Select(b => b.TextContent.Trim()).ToArray());
        Assert.Equal("Check for updates", Focused(layout));
    }

    [Fact]
    public async Task A_progress_bar_shows_only_while_a_download_or_save_percent_is_known()
    {
        var (layout, _, _) = RenderSettings();
        Assert.Empty(layout.FindAll(".update-progress"));

        void Publish(string state, int percent)
        {
            Directory.CreateDirectory(_paths.StatusDir);
            File.WriteAllText(
                _paths.StatusFile,
                $$"""{"state":"{{state}}","version":"0.2.1","percent":{{percent}},"updatedAt":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}""");
        }

        Publish("saving", 42);
        var updates = Services.GetRequiredService<UpdateService>();
        await layout.InvokeAsync(updates.Refresh);
        layout.WaitForAssertion(() =>
        {
            var bar = layout.Find(".update-progress[role=progressbar]");
            Assert.Equal("42", bar.GetAttribute("aria-valuenow"));
            // The bar is the status line: its label is the whole message, and there is no second status line.
            Assert.StartsWith("Saving the update", layout.Find(".update-progress-label").TextContent.Trim());
            Assert.Empty(layout.FindAll(".settings-status"));
        });

        Publish("downloading", 51);
        await layout.InvokeAsync(updates.Refresh);
        layout.WaitForAssertion(() =>
        {
            Assert.Equal("Downloading… 51%", layout.Find(".update-progress-label").TextContent.Trim());
            Assert.DoesNotContain("51%", layout.Find(".settings-panel").TextContent.Replace("Downloading… 51%", string.Empty));
        });

        Publish("saving", -1);
        await layout.InvokeAsync(updates.Refresh);
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".update-progress")));

        Publish("verifying", 0);
        await layout.InvokeAsync(updates.Refresh);
        layout.WaitForAssertion(() => Assert.Equal("Verifying…", layout.Find(".settings-status").TextContent.Trim()));
        Assert.Empty(layout.FindAll(".update-progress"));
    }

    [Fact]
    public async Task Arrows_move_the_highlight_between_the_two_buttons()
    {
        var (layout, _, _) = RenderSettings();

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Update now", Focused(layout));

        // The third stop is the "Include beta apps" switch (0.6.66); there is nothing below it.
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Include beta apps: Off", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Include beta apps: Off", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        Assert.Equal("Check for updates", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false));
        Assert.Equal("Update now", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowLeft", false));
        Assert.Equal("Check for updates", Focused(layout));
    }

    [Fact]
    public async Task Gamepad_dpad_moves_and_A_presses()
    {
        var (layout, _, _) = RenderSettings();

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13));
        Assert.Equal("Update now", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(0));
        layout.WaitForAssertion(() => Assert.True(File.Exists(_paths.RequestFile)));
    }

    [Fact]
    public async Task Enter_presses_the_focused_button()
    {
        var (layout, _, _) = RenderSettings();

        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Equal(1, _checker.Calls));
        Assert.False(File.Exists(_paths.RequestFile));
        layout.WaitForAssertion(() => Assert.Equal("Up to date", layout.Find(".settings-status").TextContent.Trim()));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.True(File.Exists(_paths.RequestFile)));
        Assert.Equal(1, _checker.Calls);
        layout.WaitForAssertion(() =>
            Assert.Equal("Checking…", layout.Find(".settings-status").TextContent.Trim()));
    }

    [Fact]
    public async Task Escape_goes_back_to_the_settings_menu_then_to_the_tiles()
    {
        var (layout, nav, tiles) = RenderSettings();
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));

        Assert.Equal(LauncherScreen.Settings, tiles.Screen);
        Assert.Equal(LauncherNavigation.UpdatesMenuId, tiles.MenuFocusId);
        Assert.Equal("/settings", new Uri(nav.Uri).AbsolutePath);

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));

        Assert.Equal(LauncherScreen.Home, tiles.Screen);
        Assert.Equal(LauncherNavigation.SettingsId, tiles.FocusId);
        Assert.Equal("/", new Uri(nav.Uri).AbsolutePath);
    }

    [Fact]
    public async Task Reopening_updates_starts_on_the_first_button()
    {
        var (layout, _, tiles) = RenderSettings();
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));

        tiles.Apply(NavCommand.Select);

        Assert.Equal(LauncherScreen.Updates, tiles.Screen);
        Assert.Equal(LauncherNavigation.CheckButtonId, tiles.SettingsFocusId);
    }

    [Fact]
    public void Clicking_a_button_presses_it()
    {
        var (layout, _, _) = RenderSettings();

        layout.FindAll(".setting-button")[1].Click();

        Assert.True(File.Exists(_paths.RequestFile));
        Assert.Equal("Update now", Focused(layout));
    }

    [Fact]
    public void Clicking_check_for_updates_runs_a_check()
    {
        var (layout, _, _) = RenderSettings();

        layout.FindAll(".setting-button")[0].Click();

        layout.WaitForAssertion(() => Assert.Equal(1, _checker.Calls));
        Assert.False(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void A_rollback_from_the_last_boot_is_explained_in_plain_words()
    {
        var state = Path.Combine(_dir.FullName, "state", "state.json");
        new UpdateRecord
        {
            LastResult = new LastResult { Kind = LastResult.RolledBack, Version = "0.2.1", BackTo = "0.2.0" },
        }.Save(state);

        var (layout, _, _) = RenderSettings();

        Assert.Equal(
            "The last update didn't work, so Couchbox went back to version 0.2.0.",
            layout.Find(".settings-status").TextContent.Trim());
    }
}
