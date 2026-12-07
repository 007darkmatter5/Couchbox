using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>What <c>smbclient -c ls</c> prints, from Samba, Windows and a UniFi UNAS, and what it says when it fails.</summary>
public class SmbBrowseParserTests
{
    private const string Footer = "\n\t\t104857600 blocks of size 1024. 52428800 blocks available\n";

    private const string Samba = """
          .                                   D        0  Mon Mar  4 10:00:00 2024
          ..                                  D        0  Mon Mar  4 10:00:00 2024
          Movies                              D        0  Tue Mar  5 10:11:12 2024
          games                               D        0  Tue Mar  5 10:11:12 2024
          .Trash-1000                        DH        0  Tue Mar  5 10:11:12 2024
          Music 2024                          D        0  Tue Mar  5 10:11:12 2024
          readme.txt                          N     1234  Tue Mar  5 10:11:12 2024
          Backups$                            D        0  Tue Mar  5 10:11:12 2024
          Zed                                 D        0  Tue Mar  5 10:11:12 2024
          Archive                             D        0  Tue Mar  5 10:11:12 2024
        """;

    private const string Windows = """
        Domain=[WORKGROUP] OS=[Windows 10 Pro 19045] Server=[Windows 10 Pro 6.3]
          .                                  DR        0  Sun Jan 14 18:20:01 2024
          ..                                 DR        0  Sun Jan 14 18:20:01 2024
          $RECYCLE.BIN                      DHS        0  Sat Dec  2 09:00:00 2023
          Documents                          DR        0  Sun Jan 14 18:20:01 2024
          System Volume Information         DHS        0  Sat Dec  2 09:00:00 2023
          Roms and ISOs                       D        0  Fri Feb  2 08:08:08 2024
          pagefile.sys                      AHS 8589934592  Sun Jan 14 18:20:01 2024
          Photos 2019                         D        0  Fri Feb  2 08:08:08 2024
        """;

    private const string Unas = """
        WARNING: The "syslog" option is deprecated
          .                                   D        0  Wed Jun  5 14:02:11 2024
          ..                                  D        0  Wed Jun  5 14:02:11 2024
          Café Müsic                          D        0  Wed Jun  5 14:02:11 2024
          A very long folder name that goes past thirty characters      D        0  Wed Jun  5 14:02:11 2024
          日本語のフォルダ                       D        0  Wed Jun  5 14:02:11 2024
          .@__thumb                          DH        0  Wed Jun  5 14:02:11 2024
          Team's Share                        D        0  Wed Jun  5 14:02:11 2024
          semi;colon                          D        0  Wed Jun  5 14:02:11 2024
          Disc 2 D 7                          D        0  Wed Jun  5 14:02:11 2024
          notes D 5.txt                       A     5000  Wed Jun  5 14:02:11 2024
        """;

    [Fact]
    public void Samba_output_keeps_only_visible_folders_sorted_without_case()
    {
        var (dirs, more, saw) = SmbBrowse.Parse(Samba + Footer);
        Assert.True(saw);
        Assert.False(more);
        Assert.Equal(["Archive", "games", "Movies", "Music 2024", "Zed"], dirs);
    }

    [Fact]
    public void Windows_output_hides_system_and_hidden_folders_and_keeps_names_with_spaces()
    {
        var (dirs, _, _) = SmbBrowse.Parse(Windows + Footer);
        Assert.Equal(["Documents", "Photos 2019", "Roms and ISOs"], dirs);
    }

    [Fact]
    public void Unas_output_handles_unicode_long_names_and_names_that_look_like_attributes()
    {
        var (dirs, _, saw) = SmbBrowse.Parse(Unas + Footer);
        Assert.True(saw);
        // The quote and the semicolon are left out: a folder with them can't be saved, or safely opened.
        Assert.Equal(
            ["A very long folder name that goes past thirty characters", "Café Müsic", "Disc 2 D 7", "日本語のフォルダ"],
            dirs);
    }

    [Fact]
    public void An_empty_folder_lists_only_dots_and_a_footer_is_not_an_error()
    {
        var text = "  .                                   D        0  Mon Mar  4 10:00:00 2024\n  ..                                  D        0  Mon Mar  4 10:00:00 2024\n" + Footer;
        var outcome = SmbBrowse.Classify(new CommandResult(0, text, string.Empty));
        Assert.Equal(BrowseKind.Listed, outcome.Kind);
        Assert.Empty(outcome.Dirs);
        // Even no entry lines at all, only the footer.
        Assert.Equal(BrowseKind.Listed, SmbBrowse.Classify(new CommandResult(0, Footer, string.Empty)).Kind);
    }

    [Fact]
    public void A_long_list_is_cut_at_500_and_says_so_with_carriage_returns_tolerated()
    {
        var text = new StringBuilder();
        for (var i = 0; i < 620; i++)
        {
            text.Append($"  Folder {i:D4}".PadRight(40)).Append("      D        0  Mon Mar  4 10:00:00 2024\r\n");
        }

        var (dirs, more, _) = SmbBrowse.Parse(text.ToString());
        Assert.True(more);
        Assert.Equal(SmbBrowse.MaxListed, dirs.Length);
        Assert.Equal("Folder 0000", dirs[0]);
        Assert.Equal("Folder 0499", dirs[^1]);
    }

    [Theory]
    [InlineData("NT_STATUS_ACCESS_DENIED listing \\Media\\*", BrowseKind.NotAllowed)]
    [InlineData("session setup failed: NT_STATUS_LOGON_FAILURE", BrowseKind.NotAllowed)]
    [InlineData("tree connect failed: NT_STATUS_ACCESS_DENIED", BrowseKind.NotAllowed)]
    [InlineData("NT_STATUS_OBJECT_NAME_NOT_FOUND listing \\Media\\Gone\\*", BrowseKind.NotFound)]
    [InlineData("NT_STATUS_OBJECT_PATH_NOT_FOUND listing \\a\\b\\*", BrowseKind.NotFound)]
    [InlineData("tree connect failed: NT_STATUS_BAD_NETWORK_NAME", BrowseKind.NotFound)]
    [InlineData("Connection to 192.168.1.9 failed (Error NT_STATUS_IO_TIMEOUT)", BrowseKind.TimedOut)]
    [InlineData("Connection to 192.168.1.9 failed (Error NT_STATUS_HOST_UNREACHABLE)", BrowseKind.Failed)]
    [InlineData("something odd", BrowseKind.Failed)]
    public void Failures_are_told_apart_whichever_stream_and_exit_code_they_come_with(string text, BrowseKind kind)
    {
        Assert.Equal(kind, SmbBrowse.Classify(new CommandResult(1, string.Empty, text)).Kind);
        // Some smbclient versions print the status on stdout and still exit 0.
        Assert.Equal(kind == BrowseKind.Failed && !text.Contains("NT_STATUS") ? BrowseKind.Listed : kind, SmbBrowse.Classify(new CommandResult(0, text, string.Empty)).Kind);
    }

    [Fact]
    public void A_timeout_from_the_runner_is_a_timeout_even_if_text_was_printed()
    {
        Assert.Equal(BrowseKind.TimedOut, SmbBrowse.Classify(new CommandResult(124, Samba, string.Empty)).Kind);
    }

    [Fact]
    public void A_folder_called_nt_status_cannot_make_a_good_listing_look_like_an_error()
    {
        var text = "  NT_STATUS_ACCESS_DENIED             D        0  Mon Mar  4 10:00:00 2024\n" + Footer;
        var outcome = SmbBrowse.Classify(new CommandResult(0, text, string.Empty));
        Assert.Equal(BrowseKind.Listed, outcome.Kind);
        Assert.Equal(["NT_STATUS_ACCESS_DENIED"], outcome.Dirs);
    }

    [Theory]
    [InlineData("Media", "", true)]
    [InlineData("Media", "Games", true)]
    [InlineData("Media", "Games/SNES/USA", true)]
    [InlineData("My Share", "Café Müsic/日本語", true)]
    [InlineData("Media", "..", false)]
    [InlineData("Media", "Games/../..", false)]
    [InlineData("Media", "./Games", false)]
    [InlineData("Media", "/Games", false)]
    [InlineData("Media", "Games//SNES", false)]
    [InlineData("Media", "Games/", false)]
    [InlineData("Media", "a\"b", false)]
    [InlineData("Media", "a;b", false)]
    [InlineData("Media", "a\\b", false)]
    [InlineData("Media", "a*", false)]
    [InlineData("Media", "a\nb", false)]
    [InlineData("Media", "a\0b", false)]
    [InlineData("Media/Games", "", false)]
    [InlineData("", "Games", false)]
    [InlineData("..", "", false)]
    public void Shares_and_paths_are_checked_before_they_get_near_smbclient(string share, string path, bool ok) =>
        Assert.Equal(ok, SmbBrowse.TryParse(share, path, out _));

    [Fact]
    public void Paths_have_a_depth_and_a_length_limit()
    {
        Assert.False(SmbBrowse.TryParse("S", string.Join('/', Enumerable.Repeat("a", SmbBrowse.MaxDepth + 1)), out _));
        Assert.False(SmbBrowse.TryParse("S", new string('a', 100) + "/" + new string('b', 100), out _));
        Assert.True(SmbBrowse.TryParse("S", string.Join('/', Enumerable.Repeat("a", SmbBrowse.MaxDepth)), out _));
    }

    [Fact]
    public void The_command_is_one_quoted_ls_and_the_password_is_never_in_it()
    {
        var top = SmbBrowse.Arguments("nas", "Media", [], null);
        Assert.Equal(["//nas/Media", "-m", "SMB3", "-N", "-c", "ls"], top);
        var deep = SmbBrowse.Arguments("nas", "My Media", ["Café Müsic", "Disc 2"], "/run/x/s.auth");
        Assert.Equal(["//nas/My Media", "-m", "SMB3", "-A", "/run/x/s.auth", "-c", "ls \"Café Müsic/Disc 2/*\""], deep);
        Assert.Equal("Media > Games", SmbBrowse.Title("Media", ["Games"]));
        Assert.Equal("Media/Games", SmbBrowse.FolderPath("Media", ["Games"]));
        Assert.Equal("Media", SmbBrowse.FolderPath("Media", []));
    }

    [Fact]
    public void A_sub_folder_mounts_as_server_share_folder_and_the_unit_says_so()
    {
        var entry = new FolderEntry("games", "Games", FolderTypes.Smb, "192.168.1.20", FolderValidator.Folder(FolderTypes.Smb, "Media/Games/"), FolderAccess.ReadWrite, "ROMs", DateTimeOffset.UnixEpoch, "3.1.1");
        Assert.Equal("//192.168.1.20/Media/Games", FolderUnits.Source(entry));
        var unit = FolderUnits.MountUnit(entry, new FolderPaths());
        Assert.Contains("What=//192.168.1.20/Media/Games\n", unit);
        Assert.Contains("Type=cifs\n", unit);
        Assert.Contains(",rw,", "," + FolderUnits.Options(FolderTypes.Smb, FolderAccess.ReadWrite, "3.1.1", "/c") + ",");
        Assert.Null(FolderValidator.CheckFolder(FolderTypes.Smb, "Media/Games"));
    }
}

public class BrowseCoreTests : FolderTestBase
{
    private readonly FakeSmbRunner _runner = new();
    private readonly FolderCore _core;

    public BrowseCoreTests()
    {
        _core = new FolderCore(Sys, Paths, log: l => Log.Add(l), runner: _runner, scanner: new FakeLanScanner());
        _runner.Result = new CommandResult(
            0,
            "  .                                   D        0  Mon Mar  4 10:00:00 2024\n  Games                               D        0  Mon Mar  4 10:00:00 2024\n  b.txt                               N        5  Mon Mar  4 10:00:00 2024\n\n\t\t100 blocks of size 1024. 50 blocks available\n",
            string.Empty);
    }

    private static FolderRequest Browse(string path = "", string? user = null, string? password = null) =>
        new("browse", Server: "nas", Share: "Media", Path: path, User: user, Password: password);

    [Fact]
    public async Task A_guest_browse_uses_N_and_asks_for_one_ls_below_the_share()
    {
        var r = await _core.BrowseAsync(Browse("Games/SNES"));
        Assert.True(r.Ok);
        Assert.Equal(["Games"], r.Dirs);
        Assert.False(r.More);
        var call = Assert.Single(_runner.Calls);
        Assert.Equal(SmbShares.SmbClient, call.File);
        Assert.Contains("-N", call.Args);
        Assert.DoesNotContain("-A", call.Args);
        Assert.Equal("//nas/Media", call.Args[0]);
        Assert.Equal("ls \"Games/SNES/*\"", call.Args[^1]);
    }

    [Fact]
    public async Task The_password_goes_only_into_a_private_auth_file_never_into_argv_the_log_or_the_answer()
    {
        var r = await _core.BrowseAsync(Browse("", "mark", Secret));
        Assert.True(r.Ok);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(r, FolderJson.Options));
        Assert.DoesNotContain(_runner.Calls[0].Args, a => a.Contains(Secret) || a.Contains("mark"));
        Assert.Contains(Secret, Assert.Single(_runner.AuthFileSeen));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, _runner.AuthModes[0]);
        Assert.Empty(Directory.GetFiles(Paths.ScratchDir));
        Assert.DoesNotContain(Log, l => l.Contains(Secret));
    }

    [Fact]
    public async Task Bad_paths_hosts_and_sign_ins_never_start_smbclient()
    {
        foreach (var bad in new[]
        {
            Browse("../x"), Browse("a;b"), Browse("/abs"), Browse("a\"b"), Browse("a\nb"),
            Browse() with { Share = "Me;dia" }, Browse() with { Share = "" }, Browse() with { Share = null },
            Browse() with { Server = "-oProxy" }, Browse(user: "u"), Browse() with { Path = new string('a', 300) },
        })
        {
            Assert.Equal(FolderCodes.Invalid, (await _core.BrowseAsync(bad)).Code);
        }

        Assert.Empty(_runner.Calls);
    }

    [Theory]
    [InlineData(1, "", "NT_STATUS_ACCESS_DENIED listing \\a\\*", FolderCodes.WrongPassword, "You're not allowed to open this folder.")]
    [InlineData(1, "", "session setup failed: NT_STATUS_LOGON_FAILURE", FolderCodes.WrongPassword, "You're not allowed to open this folder.")]
    [InlineData(1, "", "NT_STATUS_OBJECT_NAME_NOT_FOUND listing \\a\\*", FolderCodes.NoFolder, "That folder isn't there any more.")]
    [InlineData(1, "", "tree connect failed: NT_STATUS_BAD_NETWORK_NAME", FolderCodes.NoFolder, "That folder isn't there any more.")]
    [InlineData(124, "", "", FolderCodes.Timeout, "The server didn't answer in time.")]
    [InlineData(1, "", "NT_STATUS_HOST_UNREACHABLE", FolderCodes.Failed, "Couldn't look inside that folder.")]
    public async Task Errors_use_the_existing_codes_with_plain_sentences(int exit, string output, string error, string code, string message)
    {
        _runner.Result = new CommandResult(exit, output, error);
        var r = await _core.BrowseAsync(Browse("a"));
        Assert.False(r.Ok);
        Assert.Equal(code, r.Code);
        Assert.Equal(message, r.Message);
    }

    [Fact]
    public async Task An_empty_folder_is_an_empty_list_with_a_plain_message()
    {
        _runner.Result = new CommandResult(0, "  .   D        0  Mon Mar  4 10:00:00 2024\n  ..   D        0  Mon Mar  4 10:00:00 2024\n", string.Empty);
        var r = await _core.BrowseAsync(Browse());
        Assert.True(r.Ok);
        Assert.Empty(r.Dirs!);
        Assert.Equal(SmbBrowse.EmptyText, r.Message);
    }

    [Fact]
    public async Task Browse_and_refresh_travel_through_the_dispatcher_without_the_secret_in_logs()
    {
        var d = new FolderDispatcher(_core, l => Log.Add(l));
        var line = JsonSerializer.Serialize(Browse("Games", "mark", Secret), FolderJson.Options);
        Assert.True(line.Length < MountdCli.MaxRequestBytes);
        var answer = await d.HandleAsync(line, default);
        Assert.Contains("\"dirs\":[\"Games\"]", answer);
        Assert.DoesNotContain(Secret, answer);
        Assert.DoesNotContain(Log, l => l.Contains(Secret));
        Assert.DoesNotContain(Secret, Browse("", "mark", Secret).ToString());
        Assert.Contains("\"ok\":true", await d.HandleAsync("{\"op\":\"refresh\"}", default));
        await _core.SettleAsync();
    }
}

/// <summary>The TV flow: down into folders, "Use this folder" at any level, Back up one level at a time.</summary>
public class BrowseFlowTests
{
    private readonly MockFolderClient _client = new();
    private readonly FoldersViewModel _vm;

    public BrowseFlowTests()
    {
        _client.Servers = [new DiscoveredServer("192.168.1.30", "PC"), new DiscoveredServer("192.168.1.20", "UNAS")];
        _client.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Media", "Public"]);
        _client.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Media"], "mark", "pw");
        _client.Dirs["192.168.1.30/Media"] = ["Games", "Movies"];
        _client.Dirs["192.168.1.30/Media/Games"] = ["GBA", "SNES"];
        _client.Dirs["192.168.1.30/Media/Games/SNES"] = [];
        _client.Dirs["192.168.1.30/Public"] = [];
        _vm = new FoldersViewModel(_client) { SearchPollEvery = TimeSpan.Zero };
    }

    private async Task Choose(string id)
    {
        var dir = NavCommand.Down;
        for (var guard = 0; _vm.FocusId != id && guard < 50; guard++)
        {
            var before = _vm.FocusId;
            _vm.Handle(dir);
            if (_vm.FocusId == before)
            {
                dir = NavCommand.Up;
            }
        }

        Assert.Equal(id, _vm.FocusId);
        _vm.Handle(NavCommand.Select);
        if (!_vm.TestRunning)
        {
            await _vm.Work;
        }
    }

    private async Task ToShare(string server = "srv:192.168.1.30", string share = "share:0")
    {
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        await _vm.Work;
        await Choose(server);
        await Choose(share);
    }

    [Fact]
    public async Task A_share_opens_its_folders_with_use_this_folder_first_and_the_title_is_the_path()
    {
        await ToShare();
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal("Media", _vm.Question);
        Assert.Equal(["use", "dir:0", "dir:1"], _vm.Items.Select(i => i.Id));
        Assert.Equal(["Use this folder", "Games", "Movies"], _vm.Items.Select(i => i.Label));
        Assert.Equal("use", _vm.FocusId);

        await Choose("dir:0");
        Assert.Equal("Media > Games", _vm.Question);
        Assert.Equal(["Use this folder", "GBA", "SNES"], _vm.Items.Select(i => i.Label));
        await Choose("dir:1");
        Assert.Equal("Media > Games > SNES", _vm.Question);
        Assert.Equal(["use"], _vm.Items.Select(i => i.Id));
        Assert.Equal(SmbBrowse.EmptyText, _vm.StatusLine);
        Assert.Equal(("192.168.1.30", "Media", "Games/SNES"), (_client.BrowseCalls[^1].Server, _client.BrowseCalls[^1].Share, _client.BrowseCalls[^1].Path));
    }

    [Fact]
    public async Task Use_this_folder_at_any_level_fills_the_folder_in_the_same_format_as_typing_it()
    {
        await ToShare();
        await Choose("dir:0");
        await Choose("use");
        Assert.Equal(FoldersView.Start, _vm.View);
        Assert.Equal("Media/Games", _vm.Draft.Folder);
        Assert.Null(FolderValidator.CheckFolder(FolderTypes.Smb, _vm.Draft.Folder));
        Assert.True(_vm.Found);
        await Choose("tpl:none");
        Assert.Equal("Games", _vm.Draft.Name);
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);
    }

    [Fact]
    public async Task Use_this_folder_at_the_top_of_the_share_gives_just_the_share_name()
    {
        await ToShare();
        await Choose("use");
        Assert.Equal("Media", _vm.Draft.Folder);
        Assert.Equal(("guest", string.Empty), (_vm.Draft.User, _vm.Draft.Password));
    }

    [Fact]
    public async Task Back_goes_up_one_level_in_the_list_then_to_the_shares_then_the_servers_and_highlights_where_it_came_from()
    {
        await ToShare();
        await Choose("dir:0");
        await Choose("dir:1");
        Assert.True(_vm.Handle(NavCommand.Back));
        await _vm.Work;
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal("Media > Games", _vm.Question);
        Assert.Equal("dir:1", _vm.FocusId);
        _vm.Handle(NavCommand.Back);
        await _vm.Work;
        Assert.Equal("Media", _vm.Question);
        Assert.Equal("dir:0", _vm.FocusId);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Shares, _vm.View);
        Assert.Equal(["share:0", "share:1"], _vm.Items.Select(i => i.Id));
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Servers, _vm.View);
    }

    [Fact]
    public async Task Back_from_the_shortcut_question_returns_to_the_same_folder_list()
    {
        await ToShare();
        await Choose("dir:0");
        await Choose("use");
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal("Media > Games", _vm.Question);
        Assert.Equal(["Use this folder", "GBA", "SNES"], _vm.Items.Select(i => i.Label));
        Assert.False(_vm.Found);
    }

    [Fact]
    public async Task While_looking_the_screen_says_loading_and_back_still_works()
    {
        var gate = new TaskCompletionSource();
        _client.BrowseGate = gate.Task;
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        await _vm.Work;
        await Choose("srv:192.168.1.30");
        _vm.Handle(NavCommand.Select);
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal(SharesState.Loading, _vm.BrowseState);
        Assert.True(_vm.Looking);
        Assert.Equal("Looking inside that folder…", _vm.StatusLine);
        Assert.Empty(_vm.Items);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Shares, _vm.View);
        gate.SetResult();
        await _vm.Work;
        // The answer that arrived after leaving changes nothing.
        Assert.Equal(FoldersView.Shares, _vm.View);
    }

    [Fact]
    public async Task A_missing_timed_out_or_failed_folder_says_so_and_has_a_way_back()
    {
        await ToShare();
        _client.BrowseFailures["192.168.1.30/Media/Games"] = FolderResult.Fail(FolderCodes.Timeout, FolderSentences.Timeout);
        await Choose("dir:0");
        Assert.Equal(SharesState.Failed, _vm.BrowseState);
        Assert.Equal(FolderSentences.Timeout, _vm.StatusLine);
        Assert.Equal(["back"], _vm.Items.Select(i => i.Id));
        await Choose("back");
        await _vm.Work;
        Assert.Equal("Media", _vm.Question);
        Assert.Equal(SharesState.Ready, _vm.BrowseState);

        _client.Dirs.Remove("192.168.1.30/Media/Movies");
        await Choose("dir:1");
        Assert.Equal(SmbBrowse.NotFoundText, _vm.StatusLine);
        _vm.Handle(NavCommand.Back);
        await _vm.Work;
        Assert.Equal(SharesState.Ready, _vm.BrowseState);
    }

    [Fact]
    public async Task A_folder_that_turns_a_guest_away_asks_for_a_sign_in_and_then_shows_the_folder()
    {
        _client.Shares["192.168.1.40"] = new MockFolderClient.MockShares(["Private"], "ann", "pw");
        _client.Servers = [new DiscoveredServer("192.168.1.40", "NAS")];
        _client.Dirs["192.168.1.40/Private"] = ["Taxes"];
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        await _vm.Work;
        // The share list itself was open to guests (the mock only asks for a sign-in on a list it must refuse), so go straight to the folder:
        _client.Shares["192.168.1.40"] = new MockFolderClient.MockShares(["Private"]);
        await Choose("srv:192.168.1.40");
        // Now the folder wants a sign-in.
        _client.Shares["192.168.1.40"] = new MockFolderClient.MockShares(["Private"], "ann", "pw");
        await Choose("share:0");
        Assert.Equal(FoldersView.User, _vm.View);
        await Type("ann");
        Assert.Equal(FoldersView.Password, _vm.View);
        await Type("pw");
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal(["Use this folder", "Taxes"], _vm.Items.Select(i => i.Label));
        Assert.Equal(("ann", "pw"), (_client.BrowseCalls[^1].User, _client.BrowseCalls[^1].Password));
        await Choose("use");
        Assert.Equal(("ann", "pw"), (_vm.Draft.User, _vm.Draft.Password));
    }

    [Fact]
    public async Task Back_out_of_a_folder_sign_in_returns_to_the_share_list_still_as_a_guest()
    {
        await ToShare();
        _client.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Media", "Public"], "ann", "pw");
        await Choose("dir:0");
        Assert.Equal(FoldersView.User, _vm.View);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Shares, _vm.View);
        Assert.Equal(("guest", string.Empty), (_vm.Draft.User, _vm.Draft.Password));
    }

    [Fact]
    public async Task A_signed_in_person_who_is_refused_a_folder_just_sees_not_allowed()
    {
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        await _vm.Work;
        await Choose("srv:192.168.1.20");
        Assert.Equal(FoldersView.User, _vm.View);
        await Type("mark");
        await Type("pw");
        Assert.Equal(FoldersView.Shares, _vm.View);
        _client.BrowseFailures["192.168.1.20/Media"] = FolderResult.Fail(FolderCodes.WrongPassword, SmbBrowse.NotAllowedText);
        await Choose("share:0");
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal(SmbBrowse.NotAllowedText, _vm.StatusLine);
        Assert.Equal(["back"], _vm.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_folder_the_signed_in_user_may_not_open_says_so_and_never_asks_for_the_password_again()
    {
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        await _vm.Work;
        await Choose("srv:192.168.1.20");
        await Type("mark");
        await Type("pw");
        _client.BrowseFailures["192.168.1.20/Media"] = FolderResult.Fail(FolderCodes.AccessDenied, SmbBrowse.AccessDeniedText);
        await Choose("share:0");
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal(SmbBrowse.AccessDeniedText, _vm.StatusLine);
        Assert.Equal(["back"], _vm.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_long_list_says_only_the_first_are_shown_and_manual_entry_is_still_there()
    {
        _client.BrowseMore = true;
        await ToShare();
        Assert.Equal($"Only the first {SmbBrowse.MaxListed} folders are shown.", _vm.StatusLine);
        _vm.Handle(NavCommand.Back);
        _vm.Handle(NavCommand.Back);
        Assert.Contains("manual", _vm.Items.Select(i => i.Id));
    }

    private async Task Type(string text)
    {
        await Choose(FoldersViewModel.FieldId);
        foreach (var c in text)
        {
            _vm.HandleText(c.ToString());
        }

        var kb = _vm.Keyboard!;
        _vm.ClickKey(kb.Rows.Count - 1, kb.Rows[^1].Count - 1);
        await Choose(FoldersViewModel.NextId);
    }
}

/// <summary>Games folders start as "Can change files"; a saved folder's access can be changed (TV flow).</summary>
public class AccessFlowTests
{
    private readonly MockFolderClient _client = new(
        new FolderItem("a", "Alpha", FolderTypes.Smb, FolderAccess.ReadOnly, null, FolderState.Online, null, true),
        new FolderItem("b", "Beta", FolderTypes.Smb, FolderAccess.ReadWrite, "ROMs", FolderState.Online, null, true));
    private readonly FoldersViewModel _vm;

    public AccessFlowTests() => _vm = new FoldersViewModel(_client);

    private async Task Choose(string id)
    {
        var dir = NavCommand.Down;
        for (var guard = 0; _vm.FocusId != id && guard < 50; guard++)
        {
            var before = _vm.FocusId;
            _vm.Handle(dir);
            if (_vm.FocusId == before)
            {
                dir = NavCommand.Up;
            }
        }

        Assert.Equal(id, _vm.FocusId);
        _vm.Handle(NavCommand.Select);
        await _vm.Work;
    }

    [Fact]
    public async Task The_games_shortcut_defaults_to_can_change_files_and_media_and_plain_stay_read_only()
    {
        await _vm.RefreshAsync();
        await Choose("add");
        await Choose("tpl:games");
        Assert.Equal(FolderAccess.ReadWrite, _vm.Draft.Access);
        _vm.Handle(NavCommand.Back);
        await Choose("tpl:media");
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);
        _vm.Handle(NavCommand.Back);
        await Choose("type:smb");
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);
        // Games, then a plain type: back to read only.
        _vm.Handle(NavCommand.Back);
        await Choose("tpl:games");
        _vm.Handle(NavCommand.Back);
        await Choose("type:nfs");
        Assert.Equal(FolderAccess.ReadOnly, _vm.Draft.Access);
    }

    [Fact]
    public async Task Can_change_files_is_the_highlighted_choice_for_games_and_still_asks_before_saving()
    {
        _client.Servers = [new DiscoveredServer("192.168.1.30", "PC")];
        _client.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Media"]);
        _client.Dirs["192.168.1.30/Media"] = [];
        await _vm.RefreshAsync();
        await Choose("find");
        await Choose("srv:192.168.1.30");
        await Choose("share:0");
        await Choose("use");
        await Choose("tpl:games");
        Assert.Equal(FoldersView.Name, _vm.View);
        await Choose("next");
        Assert.Equal(FoldersView.Access, _vm.View);
        Assert.Equal("access:rw", _vm.FocusId);
        // Both choices are still there, and Read only is one press away.
        Assert.Equal(["access:ro", "access:rw"], _vm.Items.Select(i => i.Id));
        await Choose("access:rw");
        Assert.Equal(FoldersView.AccessConfirm, _vm.View);
        await Choose("rw:yes");
        Assert.Equal(FolderAccess.ReadWrite, _vm.Draft.Access);
        Assert.Equal("ROMs", _vm.Draft.UsedFor);
    }

    [Fact]
    public async Task Changing_to_can_change_files_asks_first_and_changing_to_read_only_does_not()
    {
        await _vm.RefreshAsync();
        await Choose("chgaccess:a");
        Assert.Equal(FoldersView.ChangeAccess, _vm.View);
        Assert.Equal("Let apps change files?", _vm.Question);
        Assert.Empty(_client.AccessChanges);
        await Choose("chg:no");
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Empty(_client.AccessChanges);

        await Choose("chgaccess:a");
        await Choose("chg:yes");
        Assert.Equal(("a", FolderAccess.ReadWrite), _client.AccessChanges.Single());
        Assert.Equal("Alpha can now change files.", _vm.Message);
        Assert.Equal("Change to Read only", _vm.Items.First(i => i.Id == "chgaccess:a").Label);

        await Choose("chgaccess:b");
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Equal(("b", FolderAccess.ReadOnly), _client.AccessChanges[^1]);
        Assert.Equal("Beta is now read only.", _vm.Message);
    }

    [Fact]
    public async Task Back_from_the_confirmation_changes_nothing()
    {
        await _vm.RefreshAsync();
        await Choose("chgaccess:a");
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.Empty(_client.AccessChanges);
    }
}

/// <summary>The helper's side of changing access, and of the boot refresh.</summary>
public class AccessAndBootCoreTests : FolderTestBase
{
    [Fact]
    public async Task Set_access_rewrites_the_record_and_unit_lets_go_of_the_mount_and_keeps_the_sign_in()
    {
        await Core.AddAsync(Smb("Games", "nas.local", "ROMs"));
        await Core.SettleAsync();
        var cred = File.ReadAllText(Paths.CredFile("games"));
        var mountUnit = Unit("games", "mount", Paths);
        Assert.Contains(",ro,", "," + File.ReadAllText(Path.Combine(Paths.UnitDir, mountUnit)).Split("Options=")[1].Split('\n')[0] + ",");
        Sys.Mounted.Add(Paths.MountPoint("games"));
        Sys.Systemctl.Clear();
        Sys.Mounts.Clear();

        var result = await Core.SetAccessAsync("games", FolderAccess.ReadWrite);
        await Core.SettleAsync();

        Assert.True(result.Ok);
        Assert.Equal(FolderAccess.ReadWrite, Core.List().Items!.Single().Access);
        var options = File.ReadAllText(Path.Combine(Paths.UnitDir, mountUnit)).Split("Options=")[1].Split('\n')[0];
        Assert.StartsWith("rw,", options);
        Assert.Contains("file_mode=0664", options);
        Assert.Equal(cred, File.ReadAllText(Paths.CredFile("games")));
        // Reload first, then the old mount stops, then the automount is there for the next open.
        Assert.Equal("daemon-reload", Sys.Systemctl[0]);
        Assert.Contains($"stop {mountUnit}", Sys.Systemctl);
        Assert.Contains(Paths.MountPoint("games"), Sys.Unmounts);
        Assert.Contains(Sys.Systemctl, c => c.StartsWith("start --no-block ") && c.EndsWith(".automount"));
        Assert.Empty(Sys.Mounts);
    }

    [Fact]
    public async Task Set_access_refuses_unknown_folders_and_values_and_does_nothing_when_nothing_changes()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Sys.Systemctl.Clear();
        Assert.Equal(FolderCodes.Invalid, (await Core.SetAccessAsync("../etc", FolderAccess.ReadWrite)).Code);
        Assert.Equal(FolderCodes.Invalid, (await Core.SetAccessAsync("nope", FolderAccess.ReadWrite)).Code);
        Assert.Equal(FolderCodes.Invalid, (await Core.SetAccessAsync("unas-movies", "root")).Code);
        Assert.True((await Core.SetAccessAsync("unas-movies", FolderAccess.ReadOnly)).Ok);
        Assert.Empty(Sys.Systemctl);

        var d = new FolderDispatcher(Core, l => Log.Add(l));
        Assert.Contains("\"ok\":true", await d.HandleAsync("{\"op\":\"setAccess\",\"id\":\"unas-movies\",\"access\":\"readwrite\"}", default));
        await Core.SettleAsync();
        Assert.Equal(FolderAccess.ReadWrite, Core.List().Items!.Single().Access);
    }

    // ---- boot ----------------------------------------------------------------------------------

    [Fact]
    public async Task Boot_apply_keeps_the_state_the_helper_already_found_and_only_new_folders_are_checking()
    {
        await Core.AddAsync(Nfs());
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        await Core.RefreshStatusAsync();
        Assert.All(FolderStatusFile.Read(Paths).Values, e => Assert.Equal(FolderState.Online, e.State));
        // A folder the status file has never heard of (saved by hand, say).
        var status = FolderStatusFile.Read(Paths);
        status.Remove("office-docs");
        FolderStatusFile.Write(Paths, status);

        await new FolderCore(Sys, Paths, log: l => Log.Add(l)).ApplyAtBootAsync();

        var after = FolderStatusFile.Read(Paths);
        Assert.Equal(FolderState.Online, after["unas-movies"].State);
        Assert.Equal(FolderState.Checking, after["office-docs"].State);
    }

    [Fact]
    public async Task Boot_apply_with_no_status_yet_starts_every_folder_as_checking_and_forgets_removed_ones()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        File.Delete(Paths.StatusFile);
        await new FolderCore(Sys, Paths, log: l => Log.Add(l)).ApplyAtBootAsync();
        Assert.Equal(FolderState.Checking, FolderStatusFile.Read(Paths)["unas-movies"].State);
    }

    [Fact]
    public async Task A_refresh_request_answers_at_once_and_the_real_state_shows_without_waiting_for_the_timer()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        File.Delete(Paths.StatusFile);
        var boot = new FolderCore(Sys, Paths, log: l => Log.Add(l));
        await boot.ApplyAtBootAsync();
        Assert.Equal(FolderState.Checking, Core.List().Items!.Single().State);

        Sys.TcpUp = false;
        var d = new FolderDispatcher(Core, l => Log.Add(l));
        Assert.Contains("\"ok\":true", await d.HandleAsync("{\"op\":\"refresh\"}", default));
        await Core.SettleAsync();
        Assert.Equal(FolderState.Offline, Core.List().Items!.Single().State);
    }

    [Fact]
    public async Task A_burst_of_refresh_requests_costs_one_look_while_one_is_waiting()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Sys.Tcp.Clear();
        for (var i = 0; i < 20; i++)
        {
            Core.RequestRefresh();
        }

        await Core.SettleAsync();
        Assert.InRange(Sys.Tcp.Count, 1, 3);
    }

    [Fact]
    public async Task The_apply_run_asks_the_helper_for_a_refresh_after_the_units_and_automounts_and_keeping_the_state()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        await Core.RefreshStatusAsync();
        Directory.CreateDirectory(Paths.RunDir);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(Paths.SocketPath));
        listener.Listen(2);

        string? request = null;
        FolderState? stateWhenAsked = null;
        var systemctlWhenAsked = new List<string>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptAsync();
            using var stream = new NetworkStream(client, ownsSocket: false);
            request = await MountdCli.ReadLineAsync(stream, default);
            stateWhenAsked = FolderStatusFile.Read(Paths)["unas-movies"].State;
            systemctlWhenAsked.AddRange(Sys.Systemctl);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"ok\":true}\n"));
        });
        Sys.Systemctl.Clear();

        var exit = await MountdCli.RunAsync(["apply"], Paths, Sys);
        await server.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, exit);
        Assert.Contains("\"op\":\"refresh\"", request);
        Assert.Equal(FolderState.Online, stateWhenAsked);
        Assert.Equal("daemon-reload", systemctlWhenAsked[0]);
        Assert.Contains(systemctlWhenAsked, c => c.StartsWith("start --no-block ") && c.EndsWith(".automount"));
        Assert.DoesNotContain(systemctlWhenAsked, c => c.Contains("network-online"));
    }

    [Fact]
    public async Task The_apply_run_still_succeeds_when_the_helper_is_not_listening()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        var started = DateTime.UtcNow;
        Assert.Equal(0, await MountdCli.RunAsync(["apply"], Paths, Sys));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void The_units_and_scripts_still_have_no_network_online_ordering()
    {
        var root = CollectorHarness.RepoRoot();
        var apply = File.ReadAllLines(Path.Combine(root, "image/mkosi.extra/etc/systemd/system/couchbox-mounts-apply.service"))
            .Where(l => !l.TrimStart().StartsWith('#'));
        Assert.DoesNotContain(apply, l => l.Contains("network-online") || l.Contains("remote-fs") || l.Contains("local-fs"));
    }
}

/// <summary>Three burned TV codes within 15 minutes shut web sign-in for 15 minutes.</summary>
public class WebSignInCapTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-cap-");
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Delete(true);

    private async Task<WebSettingsService> Make()
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") }, _clock);
        Assert.True(pin.Create("1234"));
        var web = new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") }, pin, new FakeDoor(), _clock, 8099, () => "192.168.1.50");
        await web.TurnOnAsync();
        return web;
    }

    private static void Burn(WebSettingsService web)
    {
        var wrong = web.Code.Current().Code == "111111" ? "222222" : "111111";
        for (var i = 0; i < TvCode.MaxWrong; i++)
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", wrong).Outcome);
        }
    }

    [Fact]
    public async Task After_three_burned_codes_even_the_right_pin_and_code_are_refused_for_fifteen_minutes()
    {
        var web = await Make();
        Burn(web);
        Burn(web);
        Assert.Equal(TimeSpan.Zero, web.LockoutLeft());
        Burn(web);

        var refused = web.SignIn("1234", web.Code.Current().Code);
        Assert.Equal(SignInOutcome.Throttled, refused.Outcome);
        Assert.Null(refused.Token);
        Assert.InRange(refused.Wait, TimeSpan.FromMinutes(14), WebSettingsService.Lockout);
        Assert.Equal(SignInOutcome.Throttled, web.SignIn("0000", "000000").Outcome);

        _clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(SignInOutcome.Throttled, web.SignIn("1234", web.Code.Current().Code).Outcome);
        _clock.Advance(TimeSpan.FromMinutes(1.1));
        var ok = web.SignIn("1234", web.Code.Current().Code);
        Assert.Equal(SignInOutcome.Ok, ok.Outcome);
        Assert.NotNull(ok.Token);
    }

    [Fact]
    public async Task Burns_spread_over_more_than_fifteen_minutes_do_not_lock_anything()
    {
        var web = await Make();
        for (var i = 0; i < 5; i++)
        {
            Burn(web);
            _clock.Advance(TimeSpan.FromMinutes(8));
        }

        Assert.Equal(TimeSpan.Zero, web.LockoutLeft());
        Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", web.Code.Current().Code).Outcome);
    }

    [Fact]
    public async Task A_wrong_pin_or_a_used_code_does_not_count_as_a_burned_code()
    {
        var web = await Make();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn("0000", web.Code.Current().Code).Outcome);
        }

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", web.Code.Current().Code).Outcome);
        }

        Assert.Equal(TimeSpan.Zero, web.LockoutLeft());
    }

    [Fact]
    public async Task The_lockout_is_memory_only_so_a_new_service_starts_clean()
    {
        var web = await Make();
        Burn(web);
        Burn(web);
        Burn(web);
        Assert.True(web.LockoutLeft() > TimeSpan.Zero);
        var fresh = new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web2") },
            new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") }, _clock), new FakeDoor(), _clock, 8099, () => "192.168.1.50");
        Assert.Equal(TimeSpan.Zero, fresh.LockoutLeft());
    }
}

public class BrowseSignInTicketTests
{
    [Fact]
    public void A_ticket_is_for_one_server_one_sign_in_and_runs_out()
    {
        var clock = new WebTestClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var tickets = new WebBrowseSignIns(clock);
        var t = tickets.Add("session-a", "nas", "mark", "pw");
        Assert.True(tickets.TryGet(t, "session-a", "nas", out var user, out var password));
        Assert.Equal(("mark", "pw"), (user, password));
        Assert.False(tickets.TryGet(t, "session-b", "nas", out _, out _));
        Assert.False(tickets.TryGet(t, "session-a", "other", out _, out _));
        Assert.False(tickets.TryGet("nope", "session-a", "nas", out _, out _));
        Assert.False(tickets.TryGet(null, "session-a", "nas", out _, out _));
        clock.Advance(WebBrowseSignIns.Life + TimeSpan.FromSeconds(1));
        Assert.False(tickets.TryGet(t, "session-a", "nas", out _, out _));
        Assert.Equal(0, tickets.Count);
    }

    [Fact]
    public void The_table_stays_small()
    {
        var tickets = new WebBrowseSignIns();
        for (var i = 0; i < 100; i++)
        {
            tickets.Add("s", "nas", "u", "p");
        }

        Assert.Equal(WebBrowseSignIns.MaxEntries, tickets.Count);
    }
}
