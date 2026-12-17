using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class RemoteRemapMapTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-remote-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private ControlsStore Store() => new(new ControlsPaths { Directory = _dir });

    private string File => Path.Combine(_dir, "controls.json");

    private void Put(string json)
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, json);
    }

    // Exactly what KeyMap did before 0.6.49 (the old hard-coded table).
    private static NavCommand? Old(string? key) => key switch
    {
        "ArrowLeft" => NavCommand.Left,
        "ArrowRight" => NavCommand.Right,
        "ArrowUp" => NavCommand.Up,
        "ArrowDown" => NavCommand.Down,
        "Enter" or "NumpadEnter" => NavCommand.Select,
        "Escape" or "BrowserBack" or "GoBack" => NavCommand.Back,
        "BrowserHome" or "GoHome" => NavCommand.Home,
        "ContextMenu" => NavCommand.OpenSettings,
        "PageUp" or "ChannelUp" => NavCommand.PagePrevious,
        "PageDown" or "ChannelDown" => NavCommand.PageNext,
        _ => null,
    };

    [Theory]
    [InlineData("ArrowLeft")]
    [InlineData("ArrowRight")]
    [InlineData("ArrowUp")]
    [InlineData("ArrowDown")]
    [InlineData("Enter")]
    [InlineData("NumpadEnter")]
    [InlineData("Escape")]
    [InlineData("BrowserBack")]
    [InlineData("GoBack")]
    [InlineData("BrowserHome")]
    [InlineData("GoHome")]
    [InlineData("ContextMenu")]
    [InlineData("PageUp")]
    [InlineData("PageDown")]
    [InlineData("ChannelUp")]
    [InlineData("ChannelDown")]
    [InlineData("BrowserSearch")]
    [InlineData("MediaPlayPause")]
    [InlineData("a")]
    [InlineData("Unidentified")]
    public void The_default_map_is_exactly_todays_keys(string key)
    {
        Assert.Equal(Old(key), KeyMap.FromKey(key));
        Assert.Equal(Old(key), KeyMap.FromKey(key, new ControlsMap()));
        Assert.Equal(Old(key), KeyMap.FromKey(key, Store().Current));
    }

    [Fact]
    public void The_default_map_has_a_way_out_and_nothing_extra()
    {
        var map = new ControlsMap();
        Assert.True(RemoteKeys.HasWayOut(RemoteKeys.Defaults()));
        Assert.Equal(10, map.RemoteKeyList.Count);
        Assert.Empty(map.LearnedKeys);
    }

    [Fact]
    public void Learning_a_button_adds_it_set_to_nothing_and_it_can_be_given_an_action()
    {
        var map = new ControlsMap();
        Assert.True(map.LearnRemote("MediaPlayPause"));
        Assert.Equal(["MediaPlayPause"], map.LearnedKeys);
        Assert.Equal(RemoteAction.Nothing, map.GetRemote("MediaPlayPause"));
        Assert.Null(KeyMap.FromKey("MediaPlayPause", map));
        Assert.True(map.TrySetRemote(["MediaPlayPause"], RemoteAction.Settings));
        Assert.Equal(NavCommand.OpenSettings, KeyMap.FromKey("MediaPlayPause", map));
        Assert.True(map.LearnRemote("MediaPlayPause"));
        Assert.Single(map.LearnedKeys);
    }

    [Theory]
    [InlineData(RemoteAction.Select, NavCommand.Select)]
    [InlineData(RemoteAction.Back, NavCommand.Back)]
    [InlineData(RemoteAction.Home, NavCommand.Home)]
    [InlineData(RemoteAction.Settings, NavCommand.OpenSettings)]
    [InlineData(RemoteAction.NextPage, NavCommand.PageNext)]
    [InlineData(RemoteAction.PreviousPage, NavCommand.PagePrevious)]
    public void Each_action_does_what_it_says(RemoteAction action, NavCommand expected)
    {
        var map = new ControlsMap();
        Assert.True(map.TrySetRemote(["ContextMenu"], action));
        Assert.Equal(expected, KeyMap.FromKey("ContextMenu", map));
        Assert.Equal(expected, action.ToNav());
    }

    [Fact]
    public void Nothing_does_nothing_and_the_old_action_is_gone()
    {
        var map = new ControlsMap();
        Assert.True(map.TrySetRemote(["ContextMenu"], RemoteAction.Nothing));
        Assert.Null(KeyMap.FromKey("ContextMenu", map));
        Assert.Null(RemoteAction.Nothing.ToNav());
        // The other buttons are untouched.
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("Escape", map));
    }

    [Fact]
    public void Every_action_has_words_and_the_list_is_complete()
    {
        foreach (var action in Enum.GetValues<RemoteAction>())
        {
            Assert.Contains(action, RemoteActions.All);
            Assert.False(string.IsNullOrWhiteSpace(action.Description()));
            Assert.Equal(action, RemoteActions.Parse(action.Name()));
            Assert.Equal(action, RemoteActions.Parse(action.FileWord()));
        }

        Assert.Null(RemoteActions.Parse("fly"));
        Assert.Null(RemoteActions.Parse(null));
    }

    [Fact]
    public void Reset_puts_the_defaults_back_and_forgets_learned_buttons()
    {
        var map = new ControlsMap();
        map.LearnRemote("MediaStop");
        map.TrySetRemote(["MediaStop"], RemoteAction.Home);
        map.TrySetRemote(["Escape", "BrowserBack", "GoBack"], RemoteAction.Nothing);
        map.TrySetRemote(["ChannelUp", "PageUp"], RemoteAction.Back);
        map.ResetRemote();
        Assert.Empty(map.LearnedKeys);
        foreach (var key in RemoteKeys.Defaults().Keys)
        {
            Assert.Equal(Old(key), KeyMap.FromKey(key, map));
        }

        Assert.Null(KeyMap.FromKey("MediaStop", map));
    }

    [Fact]
    public void The_last_back_or_home_cannot_be_taken_away()
    {
        var map = new ControlsMap();
        Assert.True(map.TrySetRemote(["BrowserHome", "GoHome"], RemoteAction.Nothing)); // Back is left
        Assert.False(map.TrySetRemote(["Escape", "BrowserBack", "GoBack"], RemoteAction.Settings));
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("Escape", map));
        // Another button can take over, then the old one may go.
        Assert.True(map.TrySetRemote(["ContextMenu"], RemoteAction.Home));
        Assert.True(map.TrySetRemote(["Escape", "BrowserBack", "GoBack"], RemoteAction.Settings));
    }

    [Fact]
    public void Arrows_and_OK_are_fixed_and_cannot_be_learned_or_saved()
    {
        var map = new ControlsMap();
        foreach (var key in new[] { "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "NumpadEnter" })
        {
            Assert.True(RemoteKeys.IsFixed(key));
            Assert.False(map.LearnRemote(key));
            Assert.False(map.TrySetRemote([key], RemoteAction.Nothing));
            Assert.False(map.HasRemoteKey(key));
        }

        Put("""{"remote":{"Enter":"nothing","ArrowUp":"home","NumpadEnter":"back","ArrowDown":"nothing"}}""");
        var loaded = Store().Current;
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("Enter", loaded));
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("NumpadEnter", loaded));
        Assert.Equal(NavCommand.Up, KeyMap.FromKey("ArrowUp", loaded));
        Assert.Equal(NavCommand.Down, KeyMap.FromKey("ArrowDown", loaded));
        Assert.Equal(10, loaded.RemoteKeyList.Count);
    }

    [Theory]
    [InlineData("Unidentified")]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Shift")]
    [InlineData("Control")]
    [InlineData("Dead")]
    public void Keys_that_cannot_be_named_or_are_typing_are_not_learned(string key)
    {
        var map = new ControlsMap();
        Assert.False(RemoteKeys.IsLearnable(key));
        Assert.False(map.LearnRemote(key));
        Assert.Empty(map.LearnedKeys);
    }

    [Fact]
    public void A_key_with_only_a_code_or_key_code_can_be_learned_and_is_named()
    {
        var map = new ControlsMap();
        Assert.True(map.LearnRemote("code:KEY_PROG1"));
        Assert.True(map.LearnRemote("keycode:178"));
        Assert.Equal("Button KEY_PROG1", RemoteKeys.Label("code:KEY_PROG1"));
        Assert.Equal("Button 178", RemoteKeys.Label("keycode:178"));
        Assert.True(map.TrySetRemote(["keycode:178"], RemoteAction.Home));
        Assert.Equal(NavCommand.Home, KeyMap.FromKey("keycode:178", map));
        Assert.Equal("Play/Pause", RemoteKeys.Label("MediaPlayPause"));
        Assert.Equal("Red", RemoteKeys.Label("ColorF0Red"));
        Assert.Equal("Channel up", RemoteKeys.Label("PageUp"));
        Assert.Equal("Media foo bar", RemoteKeys.Label("MediaFooBar"));
    }

    [Fact]
    public void Only_so_many_buttons_are_learned()
    {
        var map = new ControlsMap();
        for (var i = 0; i < RemoteKeys.MaxLearned; i++)
        {
            Assert.True(map.LearnRemote("keycode:" + (100 + i)));
        }

        Assert.False(map.LearnRemote("keycode:999"));
        Assert.Equal(RemoteKeys.MaxLearned, map.LearnedKeys.Count);
    }

    [Fact]
    public void A_remap_is_saved_and_comes_back_after_a_restart()
    {
        var store = Store();
        var map = store.Current.Clone();
        map.LearnRemote("MediaPlayPause");
        map.TrySetRemote(["MediaPlayPause"], RemoteAction.Settings);
        map.TrySetRemote(["ContextMenu"], RemoteAction.NextPage);
        map.TrySetRemote(["ChannelUp", "PageUp"], RemoteAction.Select);
        store.Save(map);

        var again = Store().Current;
        Assert.Equal(["MediaPlayPause"], again.LearnedKeys);
        Assert.Equal(NavCommand.OpenSettings, KeyMap.FromKey("MediaPlayPause", again));
        Assert.Equal(NavCommand.PageNext, KeyMap.FromKey("ContextMenu", again));
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("ChannelUp", again));
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("PageUp", again));
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("Escape", again));
        Assert.Contains("\"remote\"", System.IO.File.ReadAllText(File));
    }

    [Fact]
    public void An_old_file_without_a_remote_map_loads_with_the_defaults_and_keeps_pad_and_mouse()
    {
        Put("""{"version":1,"mouse":{"left":"select","right":"home"},"controller":{"a":"back","b":"select","x":"settings"}}""");
        var map = Store().Current;
        Assert.Equal(ControlAction.Home, map.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Back, map.Get(PadButton.A));
        Assert.Equal(ControlAction.Settings, map.Get(PadButton.X));
        Assert.Equal(10, map.RemoteKeyList.Count);
        foreach (var key in RemoteKeys.Defaults().Keys)
        {
            Assert.Equal(Old(key), KeyMap.FromKey(key, map));
        }
    }

    [Fact]
    public void Saving_a_remote_change_leaves_pad_and_mouse_as_they_were()
    {
        Put("""{"mouse":{"right":"home"},"controller":{"x":"settings"}}""");
        var store = Store();
        var map = store.Current.Clone();
        map.TrySetRemote(["ContextMenu"], RemoteAction.Nothing);
        store.Save(map);
        var again = Store().Current;
        Assert.Equal(ControlAction.Home, again.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Settings, again.Get(PadButton.X));
        Assert.Equal(ControlAction.Back, again.Get(PadButton.B));
    }

    [Fact]
    public void A_pad_change_keeps_the_remote_map()
    {
        var store = Store();
        var map = store.Current.Clone();
        map.TrySetRemote(["ContextMenu"], RemoteAction.Nothing);
        store.Save(map);
        var pad = store.Current.Clone();
        pad.TrySet(PadButton.X, ControlAction.Home);
        store.Save(pad);
        Assert.Null(KeyMap.FromKey("ContextMenu", Store().Current));
    }

    [Fact]
    public void A_saved_map_with_no_back_or_home_falls_back_to_the_defaults_for_the_remote_only()
    {
        Put("""{"mouse":{"right":"home"},"remote":{"Escape":"nothing","BrowserBack":"select","GoBack":"nothing","BrowserHome":"nothing","GoHome":"settings","ContextMenu":"home2","MediaStop":"nothing"}}""");
        var map = Store().Current;
        foreach (var key in RemoteKeys.Defaults().Keys)
        {
            Assert.Equal(Old(key), KeyMap.FromKey(key, map));
        }

        Assert.Empty(map.LearnedKeys);
        Assert.Equal(ControlAction.Home, map.Get(MouseButton.Right));
    }

    [Fact]
    public void Junk_in_the_remote_section_is_ignored_entry_by_entry()
    {
        Put("""{"remote":{"ContextMenu":"nextpage","Escape":5,"GoBack":"fly","MediaStop":"home","x":"home","Shift":"home"}}""");
        var map = Store().Current;
        Assert.Equal(NavCommand.PageNext, KeyMap.FromKey("ContextMenu", map));
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("Escape", map));
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("GoBack", map));
        Assert.Equal(NavCommand.Home, KeyMap.FromKey("MediaStop", map));
        Assert.Equal(["MediaStop"], map.LearnedKeys);
        Put("""{"remote":[1,2]}""");
        Assert.Equal(10, Store().Current.RemoteKeyList.Count);
        Put("not json");
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("Escape", Store().Current));
    }

    [Fact]
    public void Updating_from_0_6_48_changes_nothing_a_box_with_no_saved_remote_map_acts_as_before()
    {
        // A 0.6.48 box: no controls.json at all, or one written by 0.6.48 (version 1, mouse and controller only).
        Assert.Equal(NavCommand.Back, KeyMap.FromKey("GoBack", Store().Current));
        Assert.False(System.IO.File.Exists(File));
        Put("""{"version":1,"mouse":{"left":"select","right":"back","middle":"home","back":"back","forward":"nothing"},"controller":{"a":"select","b":"back","x":"nothing","y":"nothing","lb":"nothing","rb":"nothing","backView":"nothing","start":"settings","guide":"home"}}""");
        var map = Store().Current;
        foreach (var key in RemoteKeys.Defaults().Keys)
        {
            Assert.Equal(Old(key), KeyMap.FromKey(key, map));
        }

        Assert.Equal(ControlAction.Settings, map.Get(PadButton.Start));
    }
}

public class RemoteRemapPageTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-remoteui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private ControlsStore _store = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render<TPage>(string path, bool unlock = true)
        where TPage : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddScoped<PadLights>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _store = new ControlsStore(new ControlsPaths { Directory = Path.Combine(_tmp.FullName, "controls") });
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton(_store);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<TPage>(0);
                b.CloseComponent();
            })));
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string[] Rows(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".controls-row").Select(b => b.TextContent.Trim()).ToArray();

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    [Fact]
    public void Controls_has_three_buttons_and_the_third_opens_remote_buttons()
    {
        var layout = Render<SettingsControls>("/settings/controls");
        Assert.Equal(["Mouse buttons", "Controller buttons", "Remote buttons"], Rows(layout));
    }

    [Fact]
    public async Task Selecting_remote_buttons_opens_the_page_and_back_highlights_it_again()
    {
        var layout = Render<SettingsControls>("/settings/controls");
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/controls/remote", _fake.Uri);
        Assert.Equal(LauncherScreen.ControlsRemote, _nav.Screen);
        await Key(layout, "Escape");
        Assert.EndsWith("/settings/controls", _fake.Uri);
        Assert.Equal(2, _nav.ControlsIndex);
        Assert.Equal("Remote buttons", Focused(layout));
    }

    [Fact]
    public void The_remote_page_lists_the_default_buttons_a_prompt_the_actions_and_reset()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        Assert.Equal(
            ["Back: Back", "Home: Home", "Menu: Settings", "Channel up: Previous page", "Channel down: Next page", "Reset to defaults"],
            Rows(layout));
        Assert.Contains(ControlsPageModel.RemotePrompt, layout.Find(".controls-prompt").TextContent);
        Assert.Equal("Remote buttons", layout.Find("h2.settings-heading").TextContent.Trim());
        var commands = layout.Markup;
        foreach (var word in new[] { "Select", "Back", "Home", "Settings", "Next page", "Previous page", "Nothing" })
        {
            Assert.Contains(word, commands);
        }

        Assert.Contains("The arrows and OK always work", commands);
    }

    [Fact]
    public async Task Pressing_a_remote_button_names_it_adds_it_and_the_action_can_be_picked()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        await Key(layout, "MediaPlayPause");
        Assert.Contains("You pressed: Play/Pause", layout.Find(".controls-prompt").TextContent);
        Assert.Equal("Play/Pause: Nothing", Focused(layout));
        Assert.Equal(["MediaPlayPause"], _store.Current.LearnedKeys);

        // Right steps the action forward from Nothing to Select; Select (Enter) steps too.
        await Key(layout, "ArrowRight");
        Assert.Equal("Play/Pause: Select", Focused(layout));
        await Key(layout, "ArrowRight");
        Assert.Equal("Play/Pause: Back", Focused(layout));
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        Assert.Equal("Play/Pause: Settings", Focused(layout));
        Assert.Equal(RemoteAction.Settings, _store.Current.GetRemote("MediaPlayPause"));

        // Saved to the file.
        Assert.Equal(RemoteAction.Settings, new ControlsStore(new ControlsPaths { Directory = Path.Combine(_tmp.FullName, "controls") }).Current.GetRemote("MediaPlayPause"));
    }

    [Fact]
    public async Task A_button_that_only_does_nothing_or_pages_stays_on_the_page_and_is_just_named()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        await Key(layout, "ChannelDown");
        Assert.Equal(LauncherScreen.ControlsRemote, _nav.Screen);
        Assert.Contains("You pressed: Channel down", layout.Find(".controls-prompt").TextContent);
        Assert.Equal("Channel down: Next page", Focused(layout));

        // Set to Select it is only named; it does not press the row.
        await Key(layout, "ArrowRight"); // Next page -> Previous page
        await Key(layout, "ArrowRight"); // -> Nothing
        await Key(layout, "ArrowRight"); // -> Select
        Assert.Equal("Channel down: Select", Focused(layout));
        await Key(layout, "ChannelDown");
        Assert.Equal("Channel down: Select", Focused(layout));
        Assert.Equal(LauncherScreen.ControlsRemote, _nav.Screen);
    }

    [Fact]
    public async Task A_remapped_button_takes_effect_in_the_menus()
    {
        // Menu now goes Home, Channel up now opens Settings.
        var map = _store?.Current ?? null;
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        var copy = _store.Current.Clone();
        copy.TrySetRemote(["ContextMenu"], RemoteAction.Home);
        _store.Save(copy);
        await Key(layout, "ContextMenu");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        Assert.Null(map);
    }

    [Fact]
    public async Task Reset_to_defaults_brings_back_todays_keys()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        await Key(layout, "MediaStop");
        await Key(layout, "ArrowRight");
        var copy = _store.Current.Clone();
        copy.TrySetRemote(["ContextMenu"], RemoteAction.Nothing);
        _store.Save(copy);
        Assert.Contains("Menu: Nothing", Rows(layout));

        for (var i = 0; i < 10; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal("Reset to defaults", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal(["Back: Back", "Home: Home", "Menu: Settings", "Channel up: Previous page", "Channel down: Next page", "Reset to defaults"], Rows(layout));
        Assert.Empty(_store.Current.LearnedKeys);
        Assert.Equal(NavCommand.OpenSettings, KeyMap.FromKey("ContextMenu", _store.Current));
    }

    [Fact]
    public async Task The_last_way_out_is_refused_with_a_message_and_nothing_changes()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        // Back -> Nothing is fine while Home is there; then Home -> Nothing is refused.
        await Key(layout, "Enter"); // Back: Back -> Home
        Assert.Equal("Back: Home", Focused(layout));
        await Key(layout, "ArrowDown"); // Home row
        await Key(layout, "ArrowRight"); // Home -> Settings (Back row still Home)
        Assert.Equal("Home: Settings", Focused(layout));
        await Key(layout, "ArrowUp");
        await Key(layout, "ArrowRight"); // Back row Home -> Settings: the last Home would go
        Assert.Equal("Back: Home", Focused(layout));
        Assert.Contains(ControlsPageModel.RemoteRefusedText, layout.Markup);
        Assert.True(RemoteKeys.HasWayOut(RemoteKeys.Defaults()));
        Assert.Equal(RemoteAction.Home, _store.Current.GetRemote("Escape"));
    }

    [Fact]
    public async Task A_key_with_no_dom_key_is_shown_as_not_supported_and_breaks_nothing()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        await Key(layout, "Unidentified");
        Assert.Contains(ControlsPageModel.RemoteUnsupportedText, layout.Markup);
        Assert.Empty(_store.Current.LearnedKeys);
        Assert.Equal(LauncherScreen.ControlsRemote, _nav.Screen);
        // The page still works, and a key with a code is learned and named.
        await Key(layout, "code:KEY_PROG1");
        Assert.Contains("You pressed: Button KEY_PROG1", layout.Find(".controls-prompt").TextContent);
        await Key(layout, "ArrowDown");
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Controls, _nav.Screen);
    }

    [Fact]
    public async Task Arrows_and_OK_still_drive_the_page_whatever_the_map_says()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        await Key(layout, "ArrowDown");
        Assert.Equal("Home: Home", Focused(layout));
        await Key(layout, "ArrowUp");
        Assert.Equal("Back: Back", Focused(layout));
        // They are not rows and never appear as learned buttons.
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        Assert.Empty(_store.Current.LearnedKeys);
        Assert.DoesNotContain(Rows(layout), r => r.StartsWith("Arrow") || r.StartsWith("Enter"));
    }

    [Fact]
    public async Task A_remapped_back_leaves_the_page_and_the_old_key_no_longer_does()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote");
        var copy = _store.Current.Clone();
        copy.LearnRemote("MediaStop");
        copy.TrySetRemote(["MediaStop"], RemoteAction.Back);
        copy.TrySetRemote(["ContextMenu"], RemoteAction.Nothing);
        _store.Save(copy);
        await Key(layout, "ContextMenu");
        Assert.Equal(LauncherScreen.ControlsRemote, _nav.Screen);
        await Key(layout, "MediaStop");
        Assert.Equal(LauncherScreen.Controls, _nav.Screen);
    }

    [Fact]
    public async Task The_pin_gate_is_unchanged_the_page_shows_only_after_the_pin()
    {
        var layout = Render<SettingsControlsRemote>("/settings/controls/remote", unlock: false);
        Assert.True(_nav.NeedsPin);
        Assert.Empty(layout.FindAll(".controls-row"));
        Assert.Empty(layout.FindAll(".controls-layout"));
        foreach (var digit in "1234")
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }

        Assert.True(_session.IsUnlocked);
        Assert.Equal(6, layout.FindAll(".controls-row").Count);
    }

    [Fact]
    public void The_route_is_a_settings_screen_behind_the_pin_with_controls_highlighted()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/controls/remote");
        Assert.True(nav.NeedsPin);
        Assert.Equal("/settings/controls/remote", nav.Path);
        Assert.Equal(LauncherNavigation.ControlsMenuId, nav.MenuFocusId);
        Assert.Equal(2, nav.ControlsIndex);
    }
}

public class RemoteInGameTests : PlayerTestBase
{
    [Fact]
    public async Task While_a_game_runs_the_remote_map_is_not_applied_and_nothing_is_learned()
    {
        using var ctx = new TestContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddScoped<LauncherNavigation>();
        ctx.Services.AddScoped<PadLights>();
        var dir = Path.Combine(Tmp.FullName, "controls");
        var store = new ControlsStore(new ControlsPaths { Directory = dir });
        var map = store.Current.Clone();
        map.TrySetRemote(["Escape", "BrowserBack", "GoBack"], RemoteAction.Nothing);
        map.TrySetRemote(["ContextMenu"], RemoteAction.Home);
        store.Save(map);
        var session = new PinSession();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        ctx.Services.AddSingleton(pins);
        ctx.Services.AddSingleton(session);
        ctx.Services.AddSingleton(store);
        ctx.Services.AddSingleton(Player);
        var nav = ctx.Services.GetRequiredService<LauncherNavigation>();
        ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/controls/remote");
        var layout = ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsControlsRemote>(0);
                b.CloseComponent();
            })));
        session.Unlock();
        layout.Render();

        await Player.LaunchAsync(Rom);
        Assert.True(Player.IgnoreInput);
        await layout.InvokeAsync(() => layout.Instance.OnKey("MediaPlayPause", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ContextMenu", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Equal(LauncherScreen.ControlsRemote, nav.Screen);
        Assert.Empty(store.Current.LearnedKeys);
        Assert.DoesNotContain("You pressed", layout.Markup);

        // The game ends; back in the menus the map applies again.
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsPlaying);
        Time.Advance(TimeSpan.FromSeconds(3));
        Assert.False(Player.IgnoreInput);
        await layout.InvokeAsync(() => layout.Instance.OnKey("ContextMenu", false));
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }
}

public class RemoteInputScriptTests
{
    private static string Js()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "build.sh")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "src/Couchbox.Launcher/wwwroot/js/input.js"));
    }

    [Fact]
    public void The_script_keeps_the_fixed_keys_the_defaults_and_names_keys_without_a_dom_key()
    {
        var js = Js();
        foreach (var key in RemoteKeys.Defaults().Keys.Concat(["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "NumpadEnter"]))
        {
            Assert.Contains("\"" + key + "\"", js);
        }

        Assert.Contains("keycode:", js);
        Assert.Contains("code:", js);
        Assert.Contains("setLearning", js);
        Assert.Contains("remoteKeys", js);
    }

    [Fact]
    public void The_swallow_list_still_matches_KeyMap()
    {
        var js = Js();
        foreach (var key in new[] { "BrowserSearch", "BrowserForward", "BrowserRefresh", "BrowserStop", "BrowserFavorites", "GoForward" })
        {
            Assert.True(KeyMap.IsSwallowed(key));
            Assert.Contains("\"" + key + "\"", js);
        }
    }
}
