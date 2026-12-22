using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The add questions, driven with arrows, Enter and Esc, without any markup.</summary>
public class FoldersFlowTests
{
    private static FolderItem Item(string id, string name, FolderState state, string access = FolderAccess.ReadOnly) =>
        new(id, name, FolderTypes.Nfs, access, null, state, null, false);

    private readonly MockFolderClient _client = new();
    private readonly FoldersViewModel _vm;

    public FoldersFlowTests() => _vm = new FoldersViewModel(_client);

    private async Task<FoldersViewModel> Open()
    {
        await _vm.RefreshAsync();
        return _vm;
    }

    private void Press(NavCommand command) => _vm.Handle(command);

    private async Task Choose(string id)
    {
        var direction = NavCommand.Down;
        while (_vm.FocusId != id)
        {
            var before = _vm.FocusId;
            Press(direction);
            if (_vm.FocusId == before)
            {
                // At the end of the list: look the other way.
                Assert.Equal(NavCommand.Down, direction);
                direction = NavCommand.Up;
            }
        }

        Press(NavCommand.Select);
        if (!_vm.TestRunning)
        {
            await _vm.Work;
        }
    }

    /// <summary>Type a text question's answer with the on-screen keyboard open (typed on a physical keyboard), then Done.</summary>
    private async Task Fill(string text, int erase = 0)
    {
        await Choose(FoldersViewModel.FieldId);
        Assert.NotNull(_vm.Keyboard);
        for (var i = 0; i < erase; i++)
        {
            Assert.True(_vm.HandleText("Backspace"));
        }

        foreach (var c in text)
        {
            Assert.True(_vm.HandleText(c.ToString()));
        }

        var kb = _vm.Keyboard!;
        _vm.ClickKey(kb.Rows.Count - 1, kb.Rows[^1].Count - 1);
        Assert.Null(_vm.Keyboard);
        Assert.Equal(FoldersViewModel.NextId, _vm.FocusId);
        await Choose(FoldersViewModel.NextId);
    }

    private async Task StartAdd()
    {
        await Open();
        await Choose(FoldersViewModel.AddId);
        Assert.Equal(FoldersView.Start, _vm.View);
    }

    private async Task AnswerNfs(string name = "UNAS Movies")
    {
        await Choose("type:nfs");
        await Fill(name);
        await Fill("192.168.1.20");
        await Fill("/var/nfs/shared/Movies");
    }

    [Fact]
    public async Task The_list_starts_empty_and_offers_only_add()
    {
        await Open();
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Equal(new[] { "add", "find" }, _vm.Items.Select(i => i.Id).ToArray());
        Assert.Equal("Add a network folder", _vm.Items[0].Label);
    }

    [Fact]
    public async Task Each_folder_has_test_and_remove_buttons_then_add()
    {
        var client = new MockFolderClient(Item("a", "A", FolderState.Online), Item("b", "B", FolderState.Offline));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(new[] { "test:a", "remove:a", "chgaccess:a", "test:b", "remove:b", "chgaccess:b", "add", "find" }, vm.Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task The_first_screen_has_two_shortcuts_above_the_two_plain_types()
    {
        await StartAdd();
        Assert.Equal(
            new[] { "Add a Games folder", "Add a Media folder", "Windows or NAS folder (SMB)", "Linux NAS folder (NFS)" },
            _vm.Items.Select(i => i.Label).ToArray());
    }

    [Fact]
    public async Task The_games_shortcut_fills_in_name_label_hint_and_can_change_files_but_still_asks_the_type()
    {
        await StartAdd();
        await Choose("tpl:games");

        Assert.Equal(FoldersView.Type, _vm.View);
        Assert.Equal(new[] { "type:smb", "type:nfs" }, _vm.Items.Select(i => i.Id).ToArray());
        Assert.Equal("Games", _vm.Draft.Name);
        Assert.Equal("ROMs", _vm.Draft.UsedFor);
        // Games default to "Can change files" (saves, settings next to the ROMs); the person can still pick Read only.
        Assert.Equal(FolderAccess.ReadWrite, _vm.Draft.Access);

        await Choose("type:nfs");
        Assert.Equal(FoldersView.Name, _vm.View);
        Assert.Equal("Games", _vm.FieldText);
        await Choose(FoldersViewModel.NextId);
        await Fill("192.168.1.20");
        Assert.Equal(FoldersView.Folder, _vm.View);
        Assert.Equal("Choose the folder with your game files.", _vm.Template!.Hint);
        await Fill("/var/nfs/shared/ROMs");
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Equal("access:rw", _vm.FocusId);
        await Choose("access:ro");
        await _vm.Work;
        await Choose("save");

        var added = Assert.Single(_client.Added);
        Assert.Equal("Games", added.Name);
        Assert.Equal("ROMs", added.UsedFor);
        Assert.Equal(FolderAccess.ReadOnly, added.Access);
        Assert.Equal(FolderTypes.Nfs, added.Type);
    }

    [Fact]
    public async Task The_media_shortcut_has_its_own_name_hint_and_label_and_can_be_used_twice_with_a_new_name()
    {
        await StartAdd();
        await Choose("tpl:media");
        await Choose("type:smb");
        Assert.Equal("Media", _vm.Draft.Name);
        Assert.Equal("Movies, shows and music", _vm.Draft.UsedFor);
        Assert.Equal("Choose the folder with your movies, shows or music.", _vm.Template!.Hint);

        // Back to the first screen and again: the template can be used more than once, and the name changed.
        Press(NavCommand.Back);
        Press(NavCommand.Back);
        Assert.Equal(FoldersView.Start, _vm.View);
        await Choose("tpl:media");
        await Choose("type:nfs");
        await Fill("TV Shows", erase: 5);
        await Fill("nas.local");
        await Fill("/var/nfs/shared/TV Shows");
        Assert.Equal("TV Shows", _vm.Draft.Name);
        Assert.Equal("Movies, shows and music", _vm.Draft.UsedFor);
    }

    [Fact]
    public async Task A_plain_type_clears_a_shortcut_that_was_picked_before()
    {
        await StartAdd();
        await Choose("tpl:games");
        Press(NavCommand.Back);
        await Choose("type:smb");
        Assert.Equal(string.Empty, _vm.Draft.Name);
        Assert.Null(_vm.Template);
        Assert.Null(_vm.Draft.UsedFor);
    }

    [Fact]
    public async Task Nfs_skips_the_sign_in_and_smb_asks_for_user_then_password()
    {
        await StartAdd();
        await AnswerNfs();
        Assert.Equal(FoldersView.Access, _vm.View);

        Press(NavCommand.Back);
        Press(NavCommand.Back);
        Press(NavCommand.Back);
        Press(NavCommand.Back);
        Assert.Equal(FoldersView.Start, _vm.View);

        await Choose("type:smb");
        await Fill("Office");
        await Fill("nas.local");
        await Fill("Docs");
        Assert.Equal(FoldersView.User, _vm.View);
        await Fill("mark");
        Assert.Equal(FoldersView.Password, _vm.View);
        await Fill("pa55,word");
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Equal("mark", _vm.Draft.User);
    }

    [Fact]
    public async Task The_password_is_only_ever_dots_and_has_no_show_key()
    {
        await StartAdd();
        await Choose("type:smb");
        await Fill("Office");
        await Fill("nas.local");
        await Fill("Docs");
        await Fill("mark");

        await Choose(FoldersViewModel.FieldId);
        var kb = _vm.Keyboard!;
        Assert.True(kb.Secret);
        Assert.False(kb.AllowReveal);
        Assert.DoesNotContain(kb.Rows.SelectMany(r => r), k => k.Action == KeyAction.Reveal || k.Label is "Show" or "Hide");
        foreach (var c in "s3cret")
        {
            _vm.HandleText(c.ToString());
        }

        Assert.Equal("••••••", kb.Display);
        Assert.Equal("s3cret", kb.Text);
        _vm.ClickKey(kb.Rows.Count - 1, kb.Rows[^1].Count - 1);
        Assert.Equal("••••••", _vm.FieldText);
        Assert.DoesNotContain("s3cret", _vm.FieldText + _vm.Question + _vm.Help + _vm.Message);

        // Re-opening it shows dots, and pressing keys can't turn them into letters.
        await Choose(FoldersViewModel.FieldId);
        Assert.Equal("••••••", _vm.Keyboard!.Display);
        Assert.False(_vm.Keyboard.Revealed);
    }

    [Fact]
    public async Task Can_change_files_needs_a_second_confirmation_and_read_only_is_the_highlighted_default()
    {
        await StartAdd();
        await AnswerNfs();
        Assert.Equal("access:ro", _vm.FocusId);
        Assert.Equal(new[] { "Read only", "Can change files" }, _vm.Items.Select(i => i.Label).ToArray());

        await Choose("access:rw");
        Assert.Equal(FoldersView.AccessConfirm, _vm.View);
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);
        Assert.Empty(_client.Tested);

        // "No" goes back to the choice, still read only.
        await Choose("rw:no");
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);

        await Choose("access:rw");
        await Choose("rw:yes");
        await _vm.Work;
        Assert.Equal(FoldersView.Test, _vm.View);
        Assert.Equal(FolderAccess.ReadWrite, _vm.Draft.Access);
        Assert.Equal(FolderAccess.ReadWrite, Assert.Single(_client.Tested).Access);

        // Back from the test goes to the Access question, not the confirmation again.
        Press(NavCommand.Back);
        Assert.Equal(FoldersView.Access, _vm.View);
    }

    [Fact]
    public async Task A_good_test_says_connected_and_save_adds_the_folder_and_returns_to_the_list()
    {
        await StartAdd();
        await AnswerNfs();
        await Choose("access:ro");
        await _vm.Work;

        Assert.Equal(FoldersView.Test, _vm.View);
        Assert.Equal("Connected. I can see 14 folders.", _vm.TestMessage);
        Assert.Equal(new[] { "Save", "Go back" }, _vm.Items.Select(i => i.Label).ToArray());
        Assert.Equal("3.1.1", _vm.Draft.Version);

        await Choose("save");
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Equal("Added UNAS Movies.", _vm.Message);
        Assert.Equal("unas-movies", Assert.Single(_vm.Folders!).Id);
        Assert.Equal("3.1.1", Assert.Single(_client.Added).Version);
    }

    [Fact]
    public async Task The_test_says_checking_while_it_runs_and_back_cancels_it()
    {
        var gate = new TaskCompletionSource();
        _client.TestDelay = async ct => await gate.Task.WaitAsync(ct);
        await StartAdd();
        await AnswerNfs();
        await Choose("access:ro");

        Assert.True(_vm.TestRunning);
        Assert.Equal("Checking…", _vm.TestMessage);
        Assert.Empty(_vm.Items);

        Press(NavCommand.Back);
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.False(_vm.TestRunning);
        gate.SetResult();
        await _vm.Work;
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Null(_vm.TestOutcome);
    }

    [Theory]
    [InlineData(FolderCodes.NotFound)]
    [InlineData(FolderCodes.WrongPassword)]
    [InlineData(FolderCodes.NoFolder)]
    [InlineData(FolderCodes.Timeout)]
    [InlineData(FolderCodes.TooNew)]
    public async Task A_failed_test_shows_one_sentence_and_offers_save_anyway_or_go_back(string code)
    {
        _client.TestResult = FolderResult.Fail(code, FolderSentences.For(code));
        await StartAdd();
        await AnswerNfs();
        await Choose("access:ro");
        await _vm.Work;

        Assert.Equal(FolderSentences.For(code), _vm.TestMessage);
        Assert.False(_vm.TestPassed);
        Assert.Equal(new[] { "Save it anyway, I'll check later", "Go back" }, _vm.Items.Select(i => i.Label).ToArray());
        Assert.Empty(_client.Added);

        await Choose("saveanyway");
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Single(_client.Added);
        Assert.Contains("Offline", _vm.Message);
    }

    [Fact]
    public async Task Go_back_after_a_failed_test_returns_to_the_access_question()
    {
        _client.TestResult = FolderResult.Fail(FolderCodes.NotFound, FolderSentences.NotFound);
        await StartAdd();
        await AnswerNfs();
        await Choose("access:ro");
        await _vm.Work;
        await Choose("back");
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Empty(_client.Added);
    }

    [Fact]
    public async Task Back_goes_to_the_previous_question_on_every_step_and_then_to_the_list_and_then_out()
    {
        await StartAdd();
        await Choose("type:smb");
        await Fill("Office");
        await Fill("nas.local");
        await Fill("Docs");
        await Fill("mark");
        await Fill("pw");
        await Choose("access:ro");
        await _vm.Work;

        var seen = new List<FoldersView>();
        while (_vm.View != FoldersView.List)
        {
            seen.Add(_vm.View);
            Assert.True(_vm.Handle(NavCommand.Back));
        }

        Assert.Equal(
            new[]
            {
                FoldersView.Test, FoldersView.Access, FoldersView.Password, FoldersView.User,
                FoldersView.Folder, FoldersView.Server, FoldersView.Name, FoldersView.Start,
            },
            seen.ToArray());
        // On the list, Back is not used by the page: the launcher goes to the Settings list.
        Assert.False(_vm.Handle(NavCommand.Back));
        Assert.Empty(_client.Added);
        Assert.Equal(string.Empty, _vm.Draft.Password);
    }

    [Fact]
    public async Task Back_closes_the_keyboard_first_and_keeps_the_old_value()
    {
        await StartAdd();
        await Choose("type:nfs");
        await Fill("First");
        Press(NavCommand.Back);
        Assert.Equal(FoldersView.Name, _vm.View);
        await Choose(FoldersViewModel.FieldId);
        _vm.HandleText("X");
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Null(_vm.Keyboard);
        Assert.Equal(FoldersView.Name, _vm.View);
        Assert.Equal("First", _vm.Draft.Name);
    }

    [Fact]
    public async Task A_physical_keyboard_types_straight_into_a_text_question()
    {
        await StartAdd();
        await Choose("type:nfs");
        Assert.Equal(FoldersViewModel.FieldId, _vm.FocusId);
        Assert.True(_vm.HandleText("A"));
        Assert.NotNull(_vm.Keyboard);
        Assert.Equal("A", _vm.Keyboard!.Text);
        Assert.False(_vm.HandleText("Tab"));
    }

    [Fact]
    public async Task Next_with_nothing_or_nonsense_stays_and_says_why()
    {
        await StartAdd();
        await Choose("type:nfs");
        await Choose(FoldersViewModel.NextId);
        Assert.Equal(FoldersView.Name, _vm.View);
        Assert.Equal("Type a name for this folder.", _vm.FieldError);

        await Fill("Movies");
        await Fill("not a server!");
        Assert.Equal(FoldersView.Server, _vm.View);
        Assert.Equal("That doesn't look like a server name or address.", _vm.FieldError);
    }

    [Fact]
    public async Task Test_connection_on_a_card_tests_the_saved_folder_and_says_the_result()
    {
        var client = new MockFolderClient(Item("unas-movies", "UNAS Movies", FolderState.Online));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();

        vm.Handle(NavCommand.Select);
        await vm.Work;

        Assert.Equal("unas-movies", Assert.Single(client.TestedSaved));
        Assert.Equal("UNAS Movies: Connected. I can see 14 folders.", vm.Message);
        Assert.False(vm.MessageIsError);

        client.TestResult = FolderResult.Fail(FolderCodes.WrongPassword, FolderSentences.WrongPassword);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal("UNAS Movies: Wrong user name or password.", vm.Message);
        Assert.True(vm.MessageIsError);
    }

    [Fact]
    public async Task Remove_asks_first_and_never_removes_on_keep_it()
    {
        var client = new MockFolderClient(Item("a", "Alpha", FolderState.Online));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();

        vm.Handle(NavCommand.Down);
        Assert.Equal("remove:a", vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(FoldersView.Remove, vm.View);
        Assert.Equal("Remove anyway?", vm.Question);
        Assert.Equal(new[] { "Keep it", "Remove" }, vm.Items.Select(i => i.Label).ToArray());
        Assert.Equal("confirm:keep", vm.FocusId);

        vm.Handle(NavCommand.Select);
        Assert.Equal(FoldersView.List, vm.View);
        Assert.Empty(client.Removed);

        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal(new[] { "a" }, client.Removed.ToArray());
        Assert.Equal("Removed Alpha.", vm.Message);
        Assert.Empty(vm.Folders!);
    }

    [Fact]
    public async Task The_remove_screen_keeps_the_folder_name_after_the_list_changes_underneath_it()
    {
        var client = new MockFolderClient(Item("a", "Alpha", FolderState.Online));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.Equal(FoldersView.Remove, vm.View);

        await client.RemoveAsync("a");
        await vm.RefreshAsync();

        Assert.Empty(vm.Folders!);
        Assert.Equal("Alpha", vm.Removing?.Name);
    }

    [Fact]
    public async Task Back_from_the_remove_question_returns_to_the_list_without_removing()
    {
        var client = new MockFolderClient(Item("a", "Alpha", FolderState.Online));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(FoldersView.List, vm.View);
        Assert.Empty(client.Removed);
    }

    [Fact]
    public async Task A_folder_named_yes_can_still_be_removed_and_kept_apart_from_the_buttons()
    {
        var client = new MockFolderClient(Item("yes", "Yes", FolderState.Online));
        var vm = new FoldersViewModel(client);
        await vm.RefreshAsync();
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.Equal(FoldersView.Remove, vm.View);
        Assert.Empty(client.Removed);
    }

    [Fact]
    public async Task A_helper_that_cannot_be_reached_offers_try_again()
    {
        _client.Unreachable = true;
        await _vm.RefreshAsync();
        Assert.True(_vm.Unavailable);
        Assert.Equal(new[] { "retry" }, _vm.Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task Leaving_the_page_forgets_the_password()
    {
        await StartAdd();
        await Choose("type:smb");
        await Fill("Office");
        await Fill("nas.local");
        await Fill("Docs");
        await Fill("mark");
        await Fill("pw");
        Assert.Equal("pw", _vm.Draft.Password);
        _vm.Forget();
        Assert.Equal(string.Empty, _vm.Draft.Password);
    }
}

public class FoldersPageTests : TestContext
{
    private readonly MockFolderClient _client = new(
        new FolderItem("unas-movies", "UNAS Movies", FolderTypes.Nfs, FolderAccess.ReadOnly, null, FolderState.Online, null, false),
        new FolderItem("office", "Office", FolderTypes.Smb, FolderAccess.ReadWrite, null, FolderState.WrongPassword, null, true),
        new FolderItem("games", "Games", FolderTypes.Nfs, FolderAccess.ReadOnly, null, FolderState.Offline, null, false),
        new FolderItem("tv", "TV", FolderTypes.Nfs, FolderAccess.ReadOnly, null, FolderState.Checking, null, false));

    // The only places these words may show: the two type labels, and the NFS example path.
    private static readonly Regex Forbidden = new(@"\b(mount(s|ed|ing)?|nfs|smb|cifs|shares?)\b", RegexOptions.IgnoreCase);

    private static string Scrub(string text) => text
        .Replace("Windows or NAS folder (SMB)", string.Empty)
        .Replace("Linux NAS folder (NFS)", string.Empty)
        .Replace("/var/nfs/shared/Movies", string.Empty);

    private (IRenderedComponent<SettingsFolders> cut, FoldersViewModel vm, LauncherNavigation nav) Render(MockFolderClient? client = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton<IFolderClient>(client ?? _client);
        var nav = Services.GetRequiredService<LauncherNavigation>();
        var cut = RenderComponent<SettingsFolders>();
        cut.WaitForState(() => ((FoldersViewModel)nav.Page!).Folders is not null);
        return (cut, (FoldersViewModel)nav.Page!, nav);
    }

    private static string Text(IRenderedComponent<SettingsFolders> cut) =>
        Regex.Replace(cut.Find(".net-scroll").TextContent, @"\s+", " ").Trim();

    [Fact]
    public void Each_card_shows_the_name_a_status_word_the_access_and_three_buttons()
    {
        var (cut, _, _) = Render();

        var cards = cut.FindAll(".net-card");
        Assert.Equal(4, cards.Count);
        Assert.Contains("UNAS Movies", cards[0].TextContent);
        Assert.Contains("Online", cards[0].TextContent);
        Assert.Contains("Read only", cards[0].TextContent);
        Assert.Contains("Wrong password", cards[1].TextContent);
        Assert.Contains("Can change files", cards[1].TextContent);
        Assert.Contains("Offline", cards[2].TextContent);
        Assert.Contains("Checking", cards[3].TextContent);
        Assert.NotEmpty(cards[0].QuerySelectorAll(".fold-dot"));
        Assert.Equal(new[] { "Test connection", "Remove", "Change to Can change files" }, cards[0].QuerySelectorAll("button").Select(b => b.TextContent.Trim()).ToArray());
        Assert.Contains("Add a network folder", cut.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.Equal("Network folders", cut.Find("h1").TextContent);
    }

    [Fact]
    public async Task The_browse_screen_shows_the_path_use_this_folder_first_and_the_folders_inside()
    {
        var client = new MockFolderClient();
        client.Servers = [new DiscoveredServer("192.168.1.30", "PC")];
        client.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Media"]);
        client.Dirs["192.168.1.30/Media"] = ["Games", "Movies"];
        client.Dirs["192.168.1.30/Media/Games"] = [];
        var (cut, vm, _) = Render(client);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        vm.Handle(NavCommand.Select);
        await vm.Work;
        vm.Handle(NavCommand.Select);
        await vm.Work;
        cut.WaitForAssertion(() => Assert.Equal("Media", cut.Find(".net-card-title").TextContent.Trim()));
        Assert.Equal(new[] { "Use this folder", "Games", "Movies" }, cut.FindAll(".net-list button").Select(b => b.TextContent.Trim()).ToArray());
        Assert.Contains("focused", cut.FindAll(".net-list button")[0].ClassName);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        cut.WaitForAssertion(() => Assert.Equal("Media > Games", cut.Find(".net-card-title").TextContent.Trim()));
        Assert.Contains(SmbBrowse.EmptyText, cut.Find(".fold-looking").TextContent);
        Assert.Equal(new[] { "Use this folder" }, cut.FindAll(".net-list button").Select(b => b.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void The_change_access_question_is_a_page_of_its_own()
    {
        var (cut, vm, _) = Render();
        vm.Activate("chgaccess:unas-movies");
        cut.WaitForAssertion(() => Assert.Equal("Let apps change files?", cut.Find(".net-card-title").TextContent.Trim()));
        Assert.Contains("UNAS Movies", cut.Find(".net-help").TextContent);
        Assert.Equal(new[] { "No, keep it read only", "Yes, let apps change files" }, cut.FindAll(".net-buttons button").Select(b => b.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void An_empty_list_says_so_in_one_plain_sentence()
    {
        var (cut, _, _) = Render(new MockFolderClient());
        Assert.Empty(cut.FindAll(".net-card"));
        Assert.Equal("You haven't added a network folder yet.", cut.Find(".net-empty").TextContent);
    }

    [Fact]
    public void The_page_is_the_pages_nav_target_and_the_first_button_has_the_highlight()
    {
        var (cut, vm, nav) = Render();
        Assert.Same(vm, nav.Page);
        Assert.Equal("Test connection", cut.Find(".setting-button.focused").TextContent.Trim());
    }

    [Fact]
    public async Task The_family_words_never_say_mount_share_nfs_smb_or_cifs_except_the_two_type_labels()
    {
        var (cut, vm, _) = Render();
        var seen = new List<string> { Text(cut) };

        await cut.InvokeAsync(() => vm.Handle(NavCommand.Down));
        await cut.InvokeAsync(() => vm.Handle(NavCommand.Select));
        seen.Add(Text(cut)); // remove question
        await cut.InvokeAsync(() => vm.Handle(NavCommand.Back));

        // Walk the whole add flow through every question.
        await cut.InvokeAsync(() => vm.Activate("add"));
        seen.Add(Text(cut));
        await cut.InvokeAsync(() => vm.Activate("tpl:games"));
        seen.Add(Text(cut));
        await cut.InvokeAsync(() => vm.Activate("type:nfs"));
        seen.Add(Text(cut));
        foreach (var answer in new[] { "x", "x", "x" })
        {
            await cut.InvokeAsync(() =>
            {
                vm.Activate("field");
                vm.HandleText(answer);
                vm.ClickKey(vm.Keyboard!.Rows.Count - 1, vm.Keyboard.Rows[^1].Count - 1);
                vm.Activate("next");
            });
            seen.Add(Text(cut));
        }

        await cut.InvokeAsync(() => vm.Activate("access:rw"));
        seen.Add(Text(cut));

        foreach (var text in seen)
        {
            Assert.DoesNotMatch(Forbidden, Scrub(text));
        }

        Assert.Contains(seen, t => t.Contains("Windows or NAS folder (SMB)"));
        Assert.Contains(seen, t => t.Contains("Linux NAS folder (NFS)"));
    }

    [Fact]
    public async Task The_nfs_folder_question_shows_the_example_path_in_plain_words()
    {
        var (cut, vm, _) = Render(new MockFolderClient());
        await cut.InvokeAsync(() => vm.Activate("add"));
        await cut.InvokeAsync(() => vm.Activate("type:nfs"));
        foreach (var answer in new[] { "x", "192.168.1.1" })
        {
            await cut.InvokeAsync(() =>
            {
                vm.Activate("field");
                foreach (var c in answer)
                {
                    vm.HandleText(c.ToString());
                }

                vm.ClickKey(vm.Keyboard!.Rows.Count - 1, vm.Keyboard.Rows[^1].Count - 1);
                vm.Activate("next");
            });
        }

        Assert.Contains("/var/nfs/shared/Movies", Text(cut));
    }

    [Fact]
    public async Task The_games_hint_shows_on_the_folder_question()
    {
        var (cut, vm, _) = Render(new MockFolderClient());
        await cut.InvokeAsync(() => vm.Activate("add"));
        await cut.InvokeAsync(() => vm.Activate("tpl:games"));
        await cut.InvokeAsync(() => vm.Activate("type:smb"));
        await cut.InvokeAsync(() => vm.Activate("next"));
        foreach (var answer in new[] { "nas" })
        {
            await cut.InvokeAsync(() =>
            {
                vm.Activate("field");
                foreach (var c in answer)
                {
                    vm.HandleText(c.ToString());
                }

                vm.ClickKey(vm.Keyboard!.Rows.Count - 1, vm.Keyboard.Rows[^1].Count - 1);
                vm.Activate("next");
            });
        }

        Assert.Contains("Choose the folder with your game files.", Text(cut));
    }

    [Fact]
    public async Task The_password_never_appears_in_the_page_only_dots()
    {
        var (cut, vm, _) = Render(new MockFolderClient());
        await cut.InvokeAsync(() => vm.Activate("add"));
        await cut.InvokeAsync(() => vm.Activate("type:smb"));
        var steps = new[] { "Office", "nas", "Docs", "mark", "TopSecret99" };
        foreach (var answer in steps)
        {
            await cut.InvokeAsync(() =>
            {
                vm.Activate("field");
                foreach (var c in answer)
                {
                    vm.HandleText(c.ToString());
                }

                if (answer == "TopSecret99")
                {
                    Assert.DoesNotContain("TopSecret99", cut.Markup);
                }

                vm.ClickKey(vm.Keyboard!.Rows.Count - 1, vm.Keyboard.Rows[^1].Count - 1);
                vm.Activate("next");
            });
        }

        Assert.Equal(FoldersView.Access, vm.View);
        Assert.DoesNotContain("TopSecret99", cut.Markup);
        // Back on the password question: dots, never the letters, and no Show key anywhere.
        await cut.InvokeAsync(() => vm.Handle(NavCommand.Back));
        Assert.Equal(FoldersView.Password, vm.View);
        Assert.Contains("•••••••••••", cut.Markup);
        Assert.DoesNotContain("TopSecret99", cut.Markup);
        await cut.InvokeAsync(() => vm.Activate("field"));
        Assert.DoesNotContain("TopSecret99", cut.Markup);
        Assert.DoesNotContain(">Show<", cut.Markup);
        Assert.DoesNotContain(">Hide<", cut.Markup);
    }

    [Fact]
    public async Task A_failed_test_shows_the_sentence_and_the_save_anyway_button()
    {
        var client = new MockFolderClient { TestResult = FolderResult.Fail(FolderCodes.TooNew, FolderSentences.TooNew) };
        var (cut, vm, _) = Render(client);
        await cut.InvokeAsync(() => vm.Activate("add"));
        await cut.InvokeAsync(() => vm.Activate("type:nfs"));
        foreach (var answer in new[] { "N", "nas", "/x" })
        {
            await cut.InvokeAsync(() =>
            {
                vm.Activate("field");
                vm.HandleText(answer);
                vm.ClickKey(vm.Keyboard!.Rows.Count - 1, vm.Keyboard.Rows[^1].Count - 1);
                vm.Activate("next");
            });
        }

        await cut.InvokeAsync(() => vm.Activate("access:ro"));
        await vm.Work;
        cut.WaitForState(() => cut.Markup.Contains("newer sign-in type"));

        Assert.Contains("This server needs a newer sign-in type than Couchbox supports.", Text(cut));
        Assert.Contains("Save it anyway, I'll check later", cut.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.Contains("Go back", cut.FindAll("button").Select(b => b.TextContent.Trim()));
    }
}

/// <summary>The Settings list and the PIN: Network folders sits right after Network, and is behind the PIN like the rest.</summary>
public class FoldersSettingsWiringTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-foldersui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render<TPage>(string path)
        where TPage : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var store = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        store.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(store);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<TPage>(0);
                b.CloseComponent();
            })));
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static async Task Digits(IRenderedComponent<MainLayout> layout, string digits)
    {
        foreach (var digit in digits)
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }
    }

    [Fact]
    public void Settings_lists_network_folders_right_after_network()
    {
        var layout = Render<Settings>("/settings");
        _session.Unlock();
        layout.Render();

        var labels = layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();
        Assert.Equal(new[] { "Status", "Updates", "Network", "Network folders", "Bluetooth", "Sound output", "Controls", "Background" }, labels);
    }

    [Fact]
    public async Task Choosing_network_folders_opens_it_behind_the_pin_and_back_returns_to_the_list_with_it_highlighted()
    {
        var layout = Render<Settings>("/settings");
        await Digits(layout, "1234");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        Assert.Equal("Network folders", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/folders", _fake.Uri);
        Assert.Equal(LauncherScreen.Folders, _nav.Screen);

        // The PIN was already asked for this visit: no second prompt.
        Assert.True(_session.IsUnlocked);

        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.FoldersMenuId, _nav.MenuFocusId);
    }

    [Fact]
    public void The_folders_route_shows_only_the_pin_pad_until_the_pin_is_entered()
    {
        var layout = Render<SettingsFolders>("/settings/folders");
        Assert.True(_nav.NeedsPin);
        Assert.Empty(layout.FindAll(".net-scroll"));
        Assert.Equal("Enter your PIN to open Settings", layout.Find(".pin-prompt").TextContent.Trim());
    }

    [Fact]
    public async Task The_folders_route_opens_with_the_right_pin()
    {
        var layout = Render<SettingsFolders>("/settings/folders");
        await Digits(layout, "1234");
        Assert.NotEmpty(layout.FindAll(".net-scroll"));
        Assert.Equal("Network folders", layout.Find("h1").TextContent);
    }

    [Fact]
    public async Task Back_on_the_folder_list_returns_to_settings_and_back_on_a_question_goes_one_step()
    {
        var layout = Render<SettingsFolders>("/settings/folders");
        await Digits(layout, "1234");
        var vm = (FoldersViewModel)_nav.Page!;
        await vm.RefreshAsync();

        await Key(layout, "Enter"); // Add a network folder
        Assert.Equal(FoldersView.Start, vm.View);
        await Key(layout, "Escape");
        Assert.Equal(FoldersView.List, vm.View);
        Assert.Equal(LauncherScreen.Folders, _nav.Screen);

        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
    }

    [Fact]
    public void Folders_is_the_fourth_entry_in_the_navigation_model()
    {
        Assert.Equal(["status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart"], LauncherNavigation.MenuEntries);
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/folders");
        Assert.Equal(LauncherScreen.Folders, nav.Screen);
        Assert.Equal(3, nav.MenuIndex);
        Assert.Equal("/settings/folders", nav.Path);
        Assert.Equal(4, LauncherNavigation.BluetoothMenuIndex);
        Assert.Equal(5, LauncherNavigation.SoundMenuIndex);
        Assert.Equal(6, LauncherNavigation.ControlsMenuIndex);
        Assert.Equal(7, LauncherNavigation.BackgroundMenuIndex);
        Assert.Equal(8, LauncherNavigation.HelpMenuIndex);
    }
}
