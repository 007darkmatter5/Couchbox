using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.14: a share that refuses a signed-in user is "no permission", not "wrong password".</summary>
public class AccessDeniedTests : FolderTestBase
{
    private static CommandResult Done(int code, string output = "", string error = "") => new(code, output, error);

    private static CommandResult Fail(string error) => new(32, string.Empty, error);

    private async Task<Dictionary<string, FolderStatusFile.Entry>> Check()
    {
        await Core.RefreshStatusAsync();
        return FolderStatusFile.Read(Paths);
    }

    [Theory]
    // Real bad credentials stay "wrong password".
    [InlineData("CIFS: VFS: \\\\nas Send error in SessSetup = -13\nSTATUS_LOGON_FAILURE", FolderCodes.WrongPassword)]
    [InlineData("mount error(13): Permission denied\nSTATUS_LOGON_FAILURE", FolderCodes.WrongPassword)]
    [InlineData("STATUS_WRONG_PASSWORD", FolderCodes.WrongPassword)]
    [InlineData("STATUS_NO_SUCH_USER", FolderCodes.WrongPassword)]
    [InlineData("STATUS_ACCOUNT_DISABLED", FolderCodes.WrongPassword)]
    [InlineData("STATUS_ACCOUNT_LOCKED_OUT", FolderCodes.WrongPassword)]
    [InlineData("STATUS_ACCOUNT_EXPIRED", FolderCodes.WrongPassword)]
    [InlineData("STATUS_PASSWORD_EXPIRED", FolderCodes.WrongPassword)]
    [InlineData("STATUS_PASSWORD_MUST_CHANGE", FolderCodes.WrongPassword)]
    [InlineData("STATUS_LOGON_TYPE_NOT_GRANTED", FolderCodes.WrongPassword)]
    [InlineData("STATUS_NO_LOGON_SERVERS", FolderCodes.WrongPassword)]
    [InlineData("mount error(13): Required key not available", FolderCodes.WrongPassword)]
    [InlineData("mount error: logon failure", FolderCodes.WrongPassword)]
    // Both named: the sign-in is what to fix first.
    [InlineData("STATUS_LOGON_FAILURE\nSTATUS_ACCESS_DENIED", FolderCodes.WrongPassword)]
    // A bare "Permission denied" says nothing more: stays conservative.
    [InlineData("mount error(13): Permission denied", FolderCodes.WrongPassword)]
    [InlineData("mount error(126): Required key not available", FolderCodes.WrongPassword)]
    // Signed in, then refused the share.
    [InlineData("CIFS: VFS: \\\\nas Send error in TreeConnect\nSTATUS_ACCESS_DENIED", FolderCodes.AccessDenied)]
    [InlineData("mount error(13): Permission denied\nCIFS: VFS: STATUS_ACCESS_DENIED", FolderCodes.AccessDenied)]
    public void Mount_text_is_told_apart(string text, string code) =>
        Assert.Equal(code, FolderErrors.Classify(FolderTypes.Smb, Fail(text)));

    [Fact]
    public void Nfs_is_unchanged_and_a_sharing_violation_is_not_a_permission_problem()
    {
        Assert.Equal(FolderCodes.NoFolder, FolderErrors.Classify(FolderTypes.Nfs, Fail("mount.nfs: access denied by server while mounting nas:/x")));
        Assert.NotEqual(FolderCodes.AccessDenied, FolderErrors.Classify(FolderTypes.Smb, Fail("STATUS_SHARING_VIOLATION")));
    }

    [Fact]
    public void The_sentence_is_plain_and_only_the_new_code_uses_it()
    {
        Assert.Equal(
            "The server signed this user in, but won't let it open that folder. Check this user's permissions on the NAS.",
            FolderSentences.For(FolderCodes.AccessDenied));
        Assert.Equal("Wrong user name or password.", FolderSentences.For(FolderCodes.WrongPassword));
        Assert.Equal("No permission", FoldersViewModel.StateWord(FolderState.AccessDenied));
        Assert.Equal("Wrong password", FoldersViewModel.StateWord(FolderState.WrongPassword));
    }

    [Theory]
    [InlineData("tree connect failed: NT_STATUS_ACCESS_DENIED", true, ShareOutcome.AccessDenied)]
    [InlineData("tree connect failed: NT_STATUS_ACCESS_DENIED", false, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_LOGON_FAILURE", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_WRONG_PASSWORD", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_NO_SUCH_USER", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_ACCOUNT_DISABLED", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_PASSWORD_EXPIRED", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_LOGON_TYPE_NOT_GRANTED", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_NO_LOGON_SERVERS", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_LOGON_FAILURE NT_STATUS_ACCESS_DENIED", true, ShareOutcome.SignInNeeded)]
    [InlineData("NT_STATUS_HOST_UNREACHABLE", true, ShareOutcome.Unreachable)]
    public void Listing_the_folders_of_a_server(string error, bool signedIn, ShareOutcome expected) =>
        Assert.Equal(expected, SmbShares.Classify(Done(1, "", error), signedIn));

    [Theory]
    [InlineData("NT_STATUS_ACCESS_DENIED listing \\a\\*", true, BrowseKind.AccessDenied)]
    [InlineData("NT_STATUS_ACCESS_DENIED listing \\a\\*", false, BrowseKind.NotAllowed)]
    [InlineData("NT_STATUS_LOGON_FAILURE", true, BrowseKind.NotAllowed)]
    [InlineData("NT_STATUS_WRONG_PASSWORD", true, BrowseKind.NotAllowed)]
    [InlineData("NT_STATUS_ACCOUNT_LOCKED_OUT", true, BrowseKind.NotAllowed)]
    [InlineData("NT_STATUS_SHARING_VIOLATION", true, BrowseKind.NotAllowed)]
    public void Looking_inside_a_folder(string error, bool signedIn, BrowseKind expected) =>
        Assert.Equal(expected, SmbBrowse.Classify(Done(1, "", error), signedIn).Kind);

    [Fact]
    public async Task Shares_and_browse_with_a_sign_in_report_access_denied_and_a_guest_is_still_asked_to_sign_in()
    {
        var runner = new FakeSmbRunner { Result = Done(1, "", "tree connect failed: NT_STATUS_ACCESS_DENIED") };
        var core = new FolderCore(Sys, Paths, log: l => Log.Add(l), runner: runner, scanner: new FakeLanScanner());

        var shares = await core.SharesAsync(new FolderRequest("shares", Server: "nas", User: "couchbox", Password: "p"));
        Assert.False(shares.Ok);
        Assert.Equal(FolderCodes.AccessDenied, shares.Code);
        Assert.Equal(FolderSentences.AccessDenied, shares.Message);

        var browse = await core.BrowseAsync(new FolderRequest("browse", Server: "nas", Share: "Media", User: "couchbox", Password: "p"));
        Assert.Equal(FolderCodes.AccessDenied, browse.Code);
        Assert.Equal(SmbBrowse.AccessDeniedText, browse.Message);

        var guest = await core.SharesAsync(new FolderRequest("shares", Server: "nas"));
        Assert.Equal(FolderCodes.WrongPassword, guest.Code);
    }

    [Fact]
    public async Task A_bare_permission_denied_on_test_uses_the_kernel_status_when_there_is_one()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();

        Sys.MountResults.Clear();
        Sys.MountResults.Add(Fail("mount error(13): Permission denied"));
        Sys.Kernel = "CIFS: VFS: \\\\nas Send error in TreeConnect\nSTATUS_ACCESS_DENIED";
        Assert.Equal(FolderCodes.AccessDenied, (await Core.TestAsync(new FolderRequest("test", Id: "office-docs"))).Code);

        Sys.Kernel = "CIFS: VFS: STATUS_LOGON_FAILURE";
        Assert.Equal(FolderCodes.WrongPassword, (await Core.TestAsync(new FolderRequest("test", Id: "office-docs"))).Code);

        Sys.Kernel = string.Empty;
        Assert.Equal(FolderCodes.WrongPassword, (await Core.TestAsync(new FolderRequest("test", Id: "office-docs"))).Code);
    }

    [Fact]
    public async Task A_saved_folder_that_is_denied_shows_no_permission_until_a_test_works()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();

        Sys.MountResults.Clear();
        Sys.MountResults.Add(Fail("mount error(13): Permission denied\nSTATUS_ACCESS_DENIED"));
        await Core.TestAsync(new FolderRequest("test", Id: "office-docs"));
        await Core.SettleAsync();
        Assert.Equal(FolderState.AccessDenied, (await Check())["office-docs"].State);
        Assert.Equal("No permission", FoldersViewModel.StateWord(Core.List().Items![0].State));

        Sys.MountResults.Clear();
        Sys.MountResults.Add(Done(0));
        await Core.TestAsync(new FolderRequest("test", Id: "office-docs"));
        await Core.SettleAsync();
        Assert.Equal(FolderState.Online, (await Check())["office-docs"].State);
    }

    [Fact]
    public async Task A_failed_automount_whose_log_says_access_denied_is_no_permission()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        Sys.Failures[Unit("office-docs", "mount", Paths)] = "mount error(13): Permission denied\nSTATUS_ACCESS_DENIED";
        Assert.Equal(FolderState.AccessDenied, (await Check())["office-docs"].State);
    }

    [Fact]
    public void Old_saved_states_still_load_and_the_new_one_is_stored_by_name()
    {
        Directory.CreateDirectory(Paths.RunDir);
        File.WriteAllText(
            Paths.StatusFile,
            "{\"version\":1,\"folders\":{\"a\":{\"state\":\"wrongPassword\",\"checkedAt\":\"2026-12-01T00:00:00+00:00\"},\"b\":{\"state\":\"online\",\"checkedAt\":\"2026-12-01T00:00:00+00:00\"}}}");
        var read = FolderStatusFile.Read(Paths);
        Assert.Equal(FolderState.WrongPassword, read["a"].State);
        Assert.Equal(FolderState.Online, read["b"].State);

        FolderStatusFile.Write(Paths, new Dictionary<string, FolderStatusFile.Entry> { ["c"] = new(FolderState.AccessDenied, DateTimeOffset.UtcNow) });
        Assert.Equal(FolderState.AccessDenied, FolderStatusFile.Read(Paths)["c"].State);
        Assert.Contains("accessDenied", File.ReadAllText(Paths.StatusFile));
        // The old members keep their numbers.
        Assert.Equal(3, (int)FolderState.WrongPassword);
        Assert.Equal(4, (int)FolderState.AccessDenied);
    }
}
