using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>All of Settings sits behind the PIN: the layout shows the pad on every Settings route until it is entered.</summary>
public class PinUiTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-pinui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private static RenderFragment Secret() => b => b.AddMarkupContent(0, "<p class=\"secret\">inside</p>");

    private PinStore _store = null!;
    private PinSession _session = null!;
    private LauncherNavigation _nav = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render(string path, string? existingPin = "1234", RenderFragment? body = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _store = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        if (existingPin is not null)
        {
            _store.Create(existingPin);
        }

        _session = new PinSession();
        Services.AddSingleton(_store);
        Services.AddSingleton(_session);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var content = body ?? Secret();
        return RenderComponent<MainLayout>(p => p.Add(l => l.Body, content));
    }

    private string Path_ => new Uri(_fake.Uri).AbsolutePath;

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static async Task Digits(IRenderedComponent<MainLayout> layout, string digits)
    {
        foreach (var digit in digits)
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }
    }

    private static string Prompt(IRenderedComponent<MainLayout> layout) => layout.Find(".pin-prompt").TextContent.Trim();

    [Theory]
    [InlineData("/settings")]
    [InlineData("/settings/updates")]
    [InlineData("/settings/network")]
    [InlineData("/settings/folders")]
    [InlineData("/settings/help")]
    [InlineData("/settings/install")]
    [InlineData("/settings/pin")]
    [InlineData("/settings/diagnostic")]
    public void Every_settings_route_shows_the_pad_until_the_pin_is_entered(string path)
    {
        var layout = Render(path);

        Assert.Empty(layout.FindAll(".secret"));
        Assert.Equal("Enter your PIN to open Settings", Prompt(layout));
        Assert.Equal(11, layout.FindAll(".pin-key").Count);
    }

    [Fact]
    public async Task The_right_pin_opens_the_page_and_a_wrong_one_says_so()
    {
        var layout = Render("/settings");

        await Digits(layout, "9999");
        Assert.Equal("That's not the PIN.", layout.Find(".pin-message").TextContent.Trim());
        Assert.Empty(layout.FindAll(".secret"));

        await Digits(layout, "1234");
        Assert.True(_session.IsUnlocked);
        Assert.Single(layout.FindAll(".secret"));
        Assert.Empty(layout.FindAll(".pin-key"));
    }

    [Fact]
    public async Task Controller_keys_drive_the_pad_on_the_updates_route_and_back_goes_home()
    {
        var layout = Render("/settings/updates");
        Assert.Equal("5", layout.Find(".pin-key.focused").TextContent.Trim());

        await Key(layout, "ArrowUp");
        await Key(layout, "ArrowLeft");
        Assert.Equal("1", layout.Find(".pin-key.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.Single(layout.FindAll(".pin-dot.filled"));
        Assert.Equal("/settings/updates", Path_);

        await Key(layout, "Escape");
        Assert.Equal("/", Path_);
        Assert.False(_session.IsUnlocked);
        Assert.Empty(layout.FindAll(".pin-key"));
    }

    [Fact]
    public async Task Back_from_the_pad_goes_home_even_deep_in_settings()
    {
        var layout = Render("/settings/network");
        await Key(layout, "Escape");
        Assert.Equal("/", Path_);
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        Assert.Empty(layout.FindAll(".pin-key"));
    }

    [Fact]
    public async Task A_box_with_no_pin_shows_the_set_up_screen_and_setting_it_opens_settings()
    {
        var layout = Render("/settings", existingPin: null);
        Assert.Equal("Set a parental PIN", Prompt(layout));
        Assert.Equal(
            "Settings will ask for this PIN every time. Pick 4 numbers that grown-ups will remember.",
            layout.Find(".pin-intro").TextContent.Trim());

        await Digits(layout, "4321");
        Assert.Equal("Enter it again", Prompt(layout));
        await Digits(layout, "1111");
        Assert.Equal("Those didn't match. Try again.", layout.Find(".pin-message").TextContent.Trim());
        Assert.Equal("Set a parental PIN", Prompt(layout));
        Assert.False(_session.IsUnlocked);

        await Digits(layout, "4321");
        await Digits(layout, "4321");
        Assert.True(_session.IsUnlocked, "setting the PIN counts as the entry for this visit");
        Assert.Single(layout.FindAll(".secret"));
        Assert.Equal(PinResult.Correct, _store.Verify("4321"));
    }

    [Fact]
    public async Task Back_on_the_set_up_screen_goes_home_and_sets_nothing()
    {
        var layout = Render("/settings", existingPin: null);
        await Digits(layout, "4321");
        await Key(layout, "Escape");

        Assert.Equal("/", Path_);
        Assert.Equal(PinState.NotSet, _store.Status().State);
        Assert.False(_session.IsUnlocked);
        Assert.Empty(layout.FindAll(".pin-key"));
    }

    [Fact]
    public async Task The_change_page_changes_the_pin_says_so_and_returns_to_the_list()
    {
        var page = (RenderFragment)(b =>
        {
            b.OpenComponent<SettingsPin>(0);
            b.CloseComponent();
        });
        var layout = Render("/settings/pin", body: page);
        await Digits(layout, "1234");
        Assert.Contains("Plex Home profile PINs are separate.", layout.Markup);
        Assert.Equal("Enter your current PIN", Prompt(layout));

        await Digits(layout, "1234");
        Assert.Equal("Choose a new 4-digit PIN", Prompt(layout));
        await Digits(layout, "7777");
        Assert.Equal("Enter it again", Prompt(layout));
        await Digits(layout, "7777");

        Assert.Equal("/settings", Path_);
        Assert.Equal("PIN changed.", _nav.Notice);
        Assert.Equal(LauncherNavigation.PinMenuId, _nav.MenuFocusId);
        Assert.Equal(PinResult.Correct, _store.Verify("7777"));
    }

    [Fact]
    public async Task Back_from_the_change_page_returns_to_the_settings_list()
    {
        var page = (RenderFragment)(b =>
        {
            b.OpenComponent<SettingsPin>(0);
            b.CloseComponent();
        });
        var layout = Render("/settings/pin", body: page);
        await Digits(layout, "1234");

        await Key(layout, "Escape");
        Assert.Equal("/settings", Path_);
        Assert.True(_session.IsUnlocked, "still the same visit");
    }

    [Fact]
    public void The_settings_list_has_the_pin_entry_between_help_and_install()
    {
        Assert.Equal(["status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart"], LauncherNavigation.MenuEntries);
        var nav = new LauncherNavigation(new PinSession());
        nav.SetInstallOffered(true);
        Assert.Equal(["status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart", "install"], nav.Menu);
    }
}

public class PinNavigationTests
{
    private static (LauncherNavigation Nav, PinSession Session) Make()
    {
        var session = new PinSession();
        return (new LauncherNavigation(session), session);
    }

    [Fact]
    public void Entering_settings_from_home_needs_the_pin_and_the_unlock_lasts_through_every_page()
    {
        var (nav, session) = Make();
        nav.FocusTile(1);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(nav.NeedsPin);
        Assert.False(session.IsUnlocked);

        session.Unlock();
        foreach (var path in new[] { "/settings/updates", "/settings/network", "/settings/help", "/settings/pin", "/settings/diagnostic", "/settings" })
        {
            nav.SyncFromPath(path);
            Assert.True(session.IsUnlocked, path);
        }

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(session.IsUnlocked, "leaving to Home clears it");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/store")]
    [InlineData("/games")]
    public void Going_home_or_to_a_home_screen_clears_the_unlock(string path)
    {
        var (nav, session) = Make();
        nav.SyncFromPath("/settings/network");
        session.Unlock();
        nav.SyncFromPath(path);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void A_locked_pad_swallows_every_key_but_back_which_goes_home()
    {
        var (nav, session) = Make();
        nav.SyncFromPath("/settings/updates");
        var pressed = new List<string>();
        nav.SettingsActivated += pressed.Add;

        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Select);
        Assert.Empty(pressed);
        Assert.Equal(LauncherScreen.Updates, nav.Screen);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void Ten_idle_minutes_put_the_pad_back_even_on_a_sub_page()
    {
        var clock = new PinClock(DateTimeOffset.UnixEpoch);
        var session = new PinSession(clock);
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/settings/network");
        session.Unlock();
        Assert.True(session.IsUnlocked);

        clock.Advance(PinSession.IdleLimit);
        Assert.True(nav.NeedsPin);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void A_new_circuit_never_inherits_an_unlocked_settings()
    {
        var session = new PinSession();
        session.Unlock();
        _ = new LauncherNavigation(session);
        Assert.False(session.IsUnlocked);
    }
}

public class PinInstallDiskTests
{
    [Fact]
    public void The_target_gets_exactly_the_sticks_pin_state()
    {
        var script = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/install-disk"));
        var lines = script.Split('\n');
        var mkfs = Array.FindIndex(lines, l => l.Contains("mkfs.ext4 -F -q -L couchbox-data \"$p4\"", StringComparison.Ordinal));
        var copy = Array.FindIndex(lines, l => l.StartsWith("for dir in keys share pin", StringComparison.Ordinal));
        Assert.True(mkfs >= 0 && copy > mkfs, "the data partition is made fresh before anything is copied, so no old pin.json can stay");

        // The copy comes from the stick and goes into the new filesystem; nothing is merged or read from the old disk.
        Assert.Contains("cp -a \"/var/lib/couchbox/$dir\" \"$DATA/\"", script);
        Assert.DoesNotContain("--no-clobber", script);
        Assert.DoesNotContain("cp -an", script);
    }
}
