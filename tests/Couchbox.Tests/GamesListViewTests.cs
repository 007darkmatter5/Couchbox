using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.25: the Games page's View chip (tiles or list) and the file that remembers it.</summary>
public class GamesListViewTests : GamesScreenBase
{
    private GamesViewStore ViewStore => new(Games);

    private async Task<GamesViewModel> Open(GamesViewStore? store = null)
    {
        FourGames();
        var vm = new GamesViewModel(Library(), Player, viewStore: store ?? ViewStore);
        await vm.ScanAsync();
        return vm;
    }

    private static void PressView(GamesViewModel vm)
    {
        vm.ActivateBar(vm.Bar.Count - 4);
        Assert.Equal(GamesViewModel.ViewId, vm.Bar[vm.BarIndex].Id);
    }

    [Fact]
    public async Task The_view_chip_comes_before_the_ROMs_folder_and_Games_library_chips_and_says_what_is_showing()
    {
        var vm = await Open();
        Assert.Equal(GamesViewModel.ViewId, vm.Bar[^4].Id);
        Assert.Equal(GamesViewModel.RomsId, vm.Bar[^3].Id);
        Assert.Equal(GamesViewModel.LibraryId, vm.Bar[^2].Id);
        Assert.Equal(GamesViewModel.SettingsId, vm.Bar[^1].Id);
        Assert.Equal("View: Tiles", vm.ViewChipText);
        Assert.False(vm.IsList);

        PressView(vm);
        Assert.True(vm.IsList);
        Assert.Equal("View: List", vm.ViewChipText);
        PressView(vm);
        Assert.Equal("View: Tiles", vm.ViewChipText);
        // The chip never filters anything.
        Assert.Equal(4, vm.Games.Count);
        Assert.Null(vm.SystemFilter);
    }

    [Fact]
    public async Task Select_on_the_view_chip_toggles_and_keeps_the_same_highlighted_game()
    {
        var vm = await Open();
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        Assert.Equal("Super Mario World", vm.Highlighted!.Title);

        vm.Handle(NavCommand.Up);
        Assert.True(vm.InBar);
        for (var i = 0; i < 5; i++)
        {
            vm.Handle(NavCommand.Right);
        }

        Assert.Equal(GamesViewModel.ViewId, vm.Bar[vm.BarIndex].Id);
        vm.Handle(NavCommand.Select);
        Assert.True(vm.IsList);
        Assert.True(vm.InBar);
        Assert.Equal("Super Mario World", vm.Highlighted!.Title);

        vm.Handle(NavCommand.Select);
        Assert.False(vm.IsList);
        Assert.Equal("Super Mario World", vm.Highlighted!.Title);
    }

    [Fact]
    public async Task The_choice_is_saved_and_the_next_page_opens_in_it()
    {
        var vm = await Open();
        PressView(vm);
        Assert.Contains("\"list\"", File.ReadAllText(Games.ViewFile));

        var again = new GamesViewModel(Library(), Player, viewStore: ViewStore);
        Assert.True(again.IsList);
        await again.ScanAsync();
        Assert.Equal("View: List", again.ViewChipText);

        PressView(again);
        Assert.Contains("\"tiles\"", File.ReadAllText(Games.ViewFile));
        Assert.False(new GamesViewModel(Library(), Player, viewStore: ViewStore).IsList);
    }

    [Fact]
    public async Task The_list_moves_one_game_at_a_time_and_stops_at_both_ends()
    {
        var vm = await Open();
        PressView(vm);
        vm.Handle(NavCommand.Down);
        Assert.False(vm.InBar);
        Assert.Equal(0, vm.Index);

        vm.Handle(NavCommand.Down);
        Assert.Equal(1, vm.Index);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        Assert.Equal(3, vm.Index);
        Assert.Equal("Zelda", vm.Highlighted!.Title);
        vm.Handle(NavCommand.Up);
        Assert.Equal(2, vm.Index);
    }

    [Fact]
    public async Task Left_and_right_do_nothing_in_the_list_but_stay_with_the_page()
    {
        var vm = await Open();
        PressView(vm);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        Assert.Equal(1, vm.Index);
        Assert.True(vm.Handle(NavCommand.Right));
        Assert.True(vm.Handle(NavCommand.Left));
        Assert.Equal(1, vm.Index);
    }

    [Fact]
    public async Task Up_from_the_first_row_goes_to_the_bar_and_down_comes_back()
    {
        var vm = await Open();
        PressView(vm);
        vm.Handle(NavCommand.Down);
        Assert.False(vm.InBar);
        Assert.Equal(0, vm.Index);

        vm.Handle(NavCommand.Up);
        Assert.True(vm.InBar);
        Assert.Equal(0, vm.BarIndex);
        vm.Handle(NavCommand.Down);
        Assert.False(vm.InBar);
        Assert.Equal(0, vm.Index);

        // Not from the second row: that goes up one row.
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Up);
        Assert.False(vm.InBar);
        Assert.Equal(0, vm.Index);
    }

    [Fact]
    public async Task Select_in_the_list_starts_the_highlighted_game()
    {
        var vm = await Open();
        PressView(vm);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Down);
        Assert.Equal("Super Mario World", vm.Highlighted!.Title);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.True(vm.Playing);
        Assert.Equal("Super Mario World", vm.PlayingTitle);
    }

    [Fact]
    public async Task A_click_on_a_row_starts_that_game()
    {
        var vm = await Open();
        PressView(vm);
        vm.Activate(3);
        await vm.Work;
        Assert.Equal("Zelda", vm.PlayingTitle);
    }

    [Fact]
    public async Task Search_and_the_system_chip_narrow_the_list_and_the_panel_follows()
    {
        var vm = await Open();
        PressView(vm);

        vm.ActivateBar(vm.Bar.ToList().FindIndex(b => b.Label == "SNES"));
        Assert.Equal(["Super Mario World", "Zelda"], vm.Games.Select(g => g.Title));
        Assert.True(vm.IsList);
        Assert.Equal("Super Mario World", vm.Highlighted!.Title);
        Assert.Equal("SNES", vm.Highlighted.SystemName);

        vm.HandleText("z");
        Assert.Equal(["Zelda"], vm.Games.Select(g => g.Title));
        Assert.Equal("Zelda", vm.Highlighted!.Title);
        Assert.Equal("Search \"z\" · SNES · 1 game", vm.FilterLine);
    }

    [Fact]
    public async Task No_match_lines_and_the_empty_panel_are_the_same_in_the_list()
    {
        var vm = await Open();
        PressView(vm);
        vm.HandleText("q");
        vm.HandleText("q");
        vm.HandleText("q");
        Assert.Empty(vm.Games);
        Assert.Null(vm.Highlighted);
        Assert.Equal("No games match \"qqq\".", vm.NoMatchLine);
        Assert.True(vm.InBar);
    }

    [Fact]
    public void The_file_is_strict_and_never_throws()
    {
        var store = ViewStore;
        Assert.Equal(GamesView.Tiles, store.Load());

        Directory.CreateDirectory(Games.ConfigDir);
        foreach (var text in new[] { "", "not json", "[]", "{}", "{\"view\":3}", "{\"view\":\"grid\"}", "{\"view\":\"LIST\"}", "{\"view\":\"list\"" })
        {
            File.WriteAllText(Games.ViewFile, text);
            Assert.Equal(GamesView.Tiles, store.Load());
        }

        // Too big, even though it starts well.
        File.WriteAllText(Games.ViewFile, "{\"view\":\"list\"}" + new string(' ', GamesViewStore.MaxBytes));
        Assert.Equal(GamesView.Tiles, store.Load());

        File.WriteAllText(Games.ViewFile, "{\"view\":\"list\"}");
        Assert.Equal(GamesView.List, store.Load());
    }

    [Fact]
    public void Saving_writes_through_a_temp_file_for_the_launcher_user_only_and_a_bad_folder_is_just_false()
    {
        var store = ViewStore;
        Assert.True(store.Save(GamesView.List));
        Assert.False(File.Exists(Games.ViewFile + ".tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Games.ViewFile));
        }

        Assert.False(store.Save((GamesView)9));

        // A file where the folder should be: it cannot save, and does not throw.
        var blocked = Path.Combine(Tmp.FullName, "blocked");
        File.WriteAllText(blocked, "x");
        Assert.False(new GamesViewStore(Games with { ConfigDir = blocked }).Save(GamesView.List));
        Assert.Equal(GamesView.Tiles, new GamesViewStore(Games with { ConfigDir = blocked }).Load());
    }

    [Fact]
    public async Task Without_a_store_the_page_still_toggles_for_the_visit()
    {
        FourGames();
        var vm = new GamesViewModel(Library(), Player);
        await vm.ScanAsync();
        PressView(vm);
        Assert.True(vm.IsList);
    }
}

/// <summary>0.6.25: the one list of commands the TV pages and the computer page share.</summary>
public class ControlCommandsTests
{
    [Fact]
    public void Every_real_action_has_a_name_and_a_sentence_and_nothing_else_is_listed()
    {
        Assert.Equal(Enum.GetValues<ControlAction>().OrderBy(a => a), ControlCommands.Actions.OrderBy(a => a));
        var all = ControlCommands.All();
        Assert.Equal(["Select", "Back", "Home", "Settings", "Nothing", "Leave a game"], all.Select(c => c.Name));
        Assert.All(all, c => Assert.False(string.IsNullOrWhiteSpace(c.Description)));
        Assert.DoesNotContain(all, c => c.Name is "Search" or "Filter");
        Assert.Equal("Opens or presses whatever is highlighted.", all[0].Description);
        Assert.Equal("The button does nothing.", all[4].Description);
        Assert.Equal(5, ControlCommands.All(includeLeave: false).Count);
    }

    [Fact]
    public void Parse_takes_only_the_exact_words()
    {
        Assert.Equal(ControlAction.Home, ControlCommands.Parse("Home"));
        Assert.Null(ControlCommands.Parse("home"));
        Assert.Null(ControlCommands.Parse("Search"));
        Assert.Null(ControlCommands.Parse(""));
        Assert.Null(ControlCommands.Parse(null));
    }

    [Fact]
    public void The_pad_page_lists_leave_a_game_only_while_games_is_installed_and_the_mouse_page_never_does()
    {
        var store = new ControlsStore(new ControlsPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-cmds-" + Guid.NewGuid().ToString("N")) });
        var nav = new LauncherNavigation();
        Assert.Equal(5, new ControlsPageModel(ControlsPageKind.Controller, store, nav, gamesInstalled: false).Commands.Count);
        Assert.Equal("Leave a game", new ControlsPageModel(ControlsPageKind.Controller, store, nav, gamesInstalled: true).Commands[^1].Name);
        Assert.Equal(5, new ControlsPageModel(ControlsPageKind.Mouse, store, nav, gamesInstalled: true).Commands.Count);
        Assert.NotNull(new ControlsPageModel(ControlsPageKind.Controller, store, nav).CommandsNote);
        Assert.Null(new ControlsPageModel(ControlsPageKind.Mouse, store, nav).CommandsNote);
    }
}

/// <summary>0.6.25: the computer page's forms write the stores the TV uses, strictly.</summary>
public class WebControllersPageTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-webctl-");
    private readonly ControlsStore _controls;
    private readonly LeaveGameStore _leave;

    public WebControllersPageTests()
    {
        _controls = new ControlsStore(new ControlsPaths { Directory = Path.Combine(_dir.FullName, "controls") });
        _leave = new LeaveGameStore(new GamesPaths { ConfigDir = Path.Combine(_dir.FullName, "games-config") });
    }

    public void Dispose() => _dir.Delete(true);

    private static IFormCollection Form(params (string Key, string Value)[] fields) =>
        new FormCollection(fields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => new StringValues(g.Select(f => f.Value).ToArray())));

    private static (string, string)[] PadFields(params (string Button, string Action)[] changes)
    {
        var map = ControlsMap.DefaultController();
        var fields = map.Select(p => ("pad-" + p.Key, p.Value.ToString())).ToList();
        foreach (var (button, action) in changes)
        {
            fields[fields.FindIndex(f => f.Item1 == "pad-" + button)] = ("pad-" + button, action);
        }

        return [.. fields];
    }

    [Fact]
    public void The_page_lists_the_commands_the_forms_and_no_scripts_or_inline_styles()
    {
        var html = WebControllersPage.Render(_controls, gamesInstalled: true, "<input type=\"hidden\" name=\"t\" value=\"x\">", [WebLeaveGame.Render(_leave, "<input type=\"hidden\" name=\"t\" value=\"x\">")]);
        Assert.Contains("What each choice does", html);
        Assert.Contains("<dt>Select</dt><dd>Opens or presses whatever is highlighted.</dd>", html);
        Assert.Contains("<dt>Leave a game</dt>", html);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(WebLeaveGame.RecordHint), html);
        Assert.Contains("action=\"/controllers/leave\"", html);
        Assert.Contains("action=\"/controllers/controller\"", html);
        Assert.Contains("action=\"/controllers/mouse\"", html);
        Assert.Contains("<select name=\"pad-BackView\">", html);
        Assert.Contains("<select name=\"mouse-Forward\">", html);
        Assert.Contains("Back / View", html);
        Assert.Contains("Reset to defaults", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("style=", html);
        // No custom pair yet, so "Your own buttons" is not offered.
        Assert.DoesNotContain("value=\"custom\"", html);
    }

    [Fact]
    public void Leave_a_game_is_left_out_when_the_games_app_is_not_installed()
    {
        var html = WebControllersPage.Render(_controls, gamesInstalled: false, string.Empty);
        Assert.DoesNotContain("Leave a game", html);
        Assert.DoesNotContain("/controllers/leave", html);
        Assert.Contains("/controllers/controller", html);
    }

    [Fact]
    public void Your_own_buttons_show_only_once_recorded_and_the_current_choice_is_selected()
    {
        Assert.True(_leave.Save(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x131)));
        var html = WebControllersPage.Render(_controls, true, string.Empty, [WebLeaveGame.Render(_leave, string.Empty)]);
        Assert.Contains("<option value=\"custom\" selected>Your own buttons</option>", html);
    }

    [Fact]
    public void Leave_a_game_saves_a_known_word_into_the_file_the_tv_reads()
    {
        Assert.Null(WebLeaveGame.Save(_leave, Form(("choice", "lb-rb"))));
        Assert.Equal(LeaveChoice.LbRb, _leave.Load().Choice);
        Assert.Null(WebLeaveGame.Save(_leave, Form(("choice", "start-select"))));
        Assert.Equal(LeaveChoice.StartSelect, _leave.Load().Choice);
    }

    [Fact]
    public void Leave_a_game_refuses_unknown_missing_repeated_and_custom_without_a_pair()
    {
        Assert.Null(WebLeaveGame.Save(_leave, Form(("choice", "lb-rb"))));
        foreach (var form in new[] { Form(("choice", "Start")), Form(("choice", "")), Form(), Form(("choice", "lb-rb"), ("choice", "start-select")), Form(("choice", "custom")) })
        {
            Assert.Equal(WebControllersPage.UnknownText, WebLeaveGame.Save(_leave, form));
            Assert.Equal(LeaveChoice.LbRb, _leave.Load().Choice);
        }
    }

    [Fact]
    public void A_recorded_pair_survives_changing_the_choice_on_the_web()
    {
        Assert.True(_leave.Save(new LeaveGameSetting(LeaveChoice.Custom, 0x130, 0x131)));
        Assert.Null(WebLeaveGame.Save(_leave, Form(("choice", "lb-rb"))));
        var now = _leave.Load();
        Assert.Equal((LeaveChoice.LbRb, (ushort)0x130, (ushort)0x131), (now.Choice, now.CustomA, now.CustomB));
        Assert.Null(WebLeaveGame.Save(_leave, Form(("choice", "custom"))));
        Assert.Equal(LeaveChoice.Custom, _leave.Load().Choice);
    }

    [Fact]
    public void Controller_buttons_save_and_the_tv_store_changes_at_once()
    {
        var pushed = 0;
        _controls.Changed += () => pushed++;
        Assert.Null(WebControllersPage.SaveButtons(_controls, pad: true, Form(PadFields(("X", "Home"), ("Guide", "Nothing")))));
        Assert.Equal(ControlAction.Home, _controls.Current.Get(PadButton.X));
        Assert.Equal(ControlAction.Nothing, _controls.Current.Get(PadButton.Guide));
        Assert.Equal(1, pushed);
        // And it is on disk for the next start.
        Assert.Equal(ControlAction.Home, new ControlsStore(new ControlsPaths { Directory = Path.Combine(_dir.FullName, "controls") }).Current.Get(PadButton.X));
    }

    [Fact]
    public void Mouse_buttons_save_and_reset_puts_the_defaults_back()
    {
        var fields = ControlsMap.DefaultMouse().Select(p => ("mouse-" + p.Key, p.Value.ToString())).ToList();
        fields[fields.FindIndex(f => f.Item1 == "mouse-Forward")] = ("mouse-Forward", "Settings");
        Assert.Null(WebControllersPage.SaveButtons(_controls, pad: false, Form([.. fields])));
        Assert.Equal(ControlAction.Settings, _controls.Current.Get(MouseButton.Forward));

        Assert.Null(WebControllersPage.SaveButtons(_controls, pad: false, Form(("action", "reset"))));
        Assert.Equal(ControlAction.Nothing, _controls.Current.Get(MouseButton.Forward));
        Assert.Null(WebControllersPage.SaveButtons(_controls, pad: true, Form(("action", "reset"))));
    }

    [Fact]
    public void A_form_that_leaves_no_way_out_is_refused_with_the_tv_sentence_and_changes_nothing()
    {
        var all = ControlsMap.DefaultController().Keys.Select(k => (k.ToString(), "Nothing")).ToArray();
        var before = _controls.Current;
        Assert.Equal(ControlsPageModel.RefusedText, WebControllersPage.SaveButtons(_controls, pad: true, Form(PadFields(all))));
        Assert.Same(before, _controls.Current);
        Assert.Equal(ControlAction.Select, _controls.Current.Get(PadButton.A));
        Assert.False(File.Exists(Path.Combine(_dir.FullName, "controls", "controls.json")));

        var mouse = ControlsMap.DefaultMouse().Select(p => ("mouse-" + p.Key, "Nothing")).ToArray();
        Assert.Equal(ControlsPageModel.RefusedText, WebControllersPage.SaveButtons(_controls, pad: false, Form(mouse)));
        Assert.Equal(ControlAction.Select, _controls.Current.Get(MouseButton.Left));
    }

    [Fact]
    public void Unknown_missing_repeated_or_odd_words_refuse_everything_and_save_nothing()
    {
        var before = _controls.Current;
        var bad = new[]
        {
            Form(PadFields(("X", "Search"))),
            Form(PadFields(("X", "home"))),
            Form(PadFields(("X", ""))),
            Form(PadFields(("X", "Select\n"))),
            Form(PadFields().Where(f => f.Item1 != "pad-Y").ToArray()),
            Form([.. PadFields(), ("pad-A", "Back")]),
            Form([.. PadFields(), ("action", "explode")]),
        };
        foreach (var form in bad)
        {
            Assert.Equal(WebControllersPage.UnknownText, WebControllersPage.SaveButtons(_controls, pad: true, form));
        }

        Assert.Same(before, _controls.Current);
        Assert.Equal(WebControllersPage.UnknownText, WebControllersPage.SaveButtons(_controls, pad: false, Form(("mouse-Left", "Select"))));
    }
}
