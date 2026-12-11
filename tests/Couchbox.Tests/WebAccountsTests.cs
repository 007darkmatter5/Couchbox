using Bunit;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Web accounts (0.6.10): the store, with a fake clock and the cheapest allowed hash cost.</summary>
public class WebAccountsStoreTests : IDisposable
{
    private const string Good = "correct horse battery";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-accounts-");
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Delete(true);

    private WebSettingsPaths Paths => new() { Directory = Path.Combine(_dir.FullName, "web") };

    private WebAccounts Make() => new(Paths, _clock, 100_000);

    [Fact]
    public void Create_and_verify_match_names_without_regard_to_case()
    {
        var accounts = Make();
        Assert.Equal(AccountsState.None, accounts.State());
        Assert.True(accounts.Create("Alice.B-1_x", Good).Ok);
        Assert.Equal(AccountsState.Ready, accounts.State());
        Assert.Equal(["Alice.B-1_x"], accounts.List());
        var ok = accounts.Verify("ALICE.b-1_X", Good);
        Assert.Equal(AccountVerifyOutcome.Ok, ok.Outcome);
        Assert.Equal("Alice.B-1_x", ok.Username);
        Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("Alice.B-1_x", Good + " ").Outcome);
    }

    [Fact]
    public void A_duplicate_name_is_refused_even_in_another_case()
    {
        var accounts = Make();
        Assert.True(accounts.Create("Mum", Good).Ok);
        Assert.Equal(AccountCreateOutcome.Duplicate, accounts.Create("mUM", Good).Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("café")]
    [InlineData("a/b")]
    [InlineData("123456789012345678901234567890123")]
    public void Bad_usernames_are_refused(string name) =>
        Assert.Equal(AccountCreateOutcome.BadUsername, Make().Create(name, Good).Outcome);

    [Fact]
    public void Password_length_limits_and_nothing_is_trimmed()
    {
        var accounts = Make();
        Assert.Equal(AccountCreateOutcome.BadPassword, accounts.Create("a", "1234567").Outcome);
        Assert.Equal(AccountCreateOutcome.BadPassword, accounts.Create("a", new string('x', 129)).Outcome);
        Assert.True(accounts.Create("a", new string('x', 128)).Ok);
        Assert.True(accounts.Create("b", "  spaced out  ").Ok);
        Assert.Equal(AccountVerifyOutcome.Ok, accounts.Verify("b", "  spaced out  ").Outcome);
        Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("b", "spaced out").Outcome);
    }

    [Fact]
    public void At_most_eight_accounts()
    {
        var accounts = Make();
        for (var i = 0; i < 8; i++)
        {
            Assert.True(accounts.Create("user" + i, Good).Ok);
        }

        Assert.Equal(AccountCreateOutcome.TooMany, accounts.Create("user9", Good).Outcome);
    }

    [Fact]
    public void The_file_is_0600_and_holds_no_plaintext_password()
    {
        var accounts = Make();
        Assert.True(accounts.Create("Mum", "S3cret-Phrase-Here").Ok);
        Assert.True(accounts.ChangePassword("Mum", "Another-S3cret-Phrase").Ok);
        var path = Paths.AccountsFile;
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("S3cret-Phrase-Here", text);
        Assert.DoesNotContain("Another-S3cret-Phrase", text);
        Assert.Contains("\"iterations\": 100000", text);
        Assert.False(File.Exists(path + ".tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("{\"version\":2,\"accounts\":[]}")]
    [InlineData("{\"version\":1,\"accounts\":[{\"username\":\"a\",\"salt\":\"AAAAAAAAAAAAAAAAAAAAAA==\",\"hash\":\"AAAA\",\"iterations\":100000,\"created\":\"x\",\"failed\":0,\"lockedUntil\":null,\"lockouts\":0}]}")]
    [InlineData("{\"version\":1,\"accounts\":[{\"username\":\"a\",\"salt\":\"AAAAAAAAAAAAAAAAAAAAAA==\",\"hash\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\",\"iterations\":5,\"created\":\"x\",\"failed\":0,\"lockedUntil\":null,\"lockouts\":0}]}")]
    public void A_damaged_file_is_unreadable_never_no_accounts(string content)
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.AccountsFile, content);
        var accounts = Make();
        Assert.Equal(AccountsState.Unreadable, accounts.State());
        Assert.Empty(accounts.List());
        Assert.NotEqual(AccountVerifyOutcome.Ok, accounts.Verify("a", Good).Outcome);
        Assert.Equal(AccountCreateOutcome.Unreadable, accounts.Create("a", Good).Outcome);
        Assert.Equal(content, File.ReadAllText(Paths.AccountsFile));
    }

    [Fact]
    public void Five_wrong_tries_lock_for_a_minute_then_double_and_a_right_password_resets()
    {
        var accounts = Make();
        Assert.True(accounts.Create("mum", Good).Ok);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("mum", "wrong password").Outcome);
        }

        var locked = accounts.Verify("mum", Good);
        Assert.Equal(AccountVerifyOutcome.Locked, locked.Outcome);
        Assert.InRange(locked.Wait, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1));

        // The lock survives a restart (a new store on the same file).
        Assert.Equal(AccountVerifyOutcome.Locked, Make().Verify("mum", Good).Outcome);

        _clock.Advance(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 5; i++)
        {
            accounts.Verify("mum", "wrong password");
        }

        var second = accounts.Verify("mum", Good);
        Assert.Equal(AccountVerifyOutcome.Locked, second.Outcome);
        Assert.InRange(second.Wait, TimeSpan.FromSeconds(119), TimeSpan.FromMinutes(2));

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(AccountVerifyOutcome.Ok, accounts.Verify("mum", Good).Outcome);
        // Reset: five more wrong tries lock for one minute again, not four.
        for (var i = 0; i < 5; i++)
        {
            accounts.Verify("mum", "wrong password");
        }

        Assert.InRange(accounts.Verify("mum", Good).Wait, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void An_unknown_name_gets_the_same_answers_and_the_same_lockout()
    {
        var accounts = Make();
        Assert.True(accounts.Create("mum", Good).Ok);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("mum", "x").Outcome);
            Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("Ghost", "x").Outcome);
        }

        var known = accounts.Verify("mum", "x");
        var unknown = accounts.Verify("GHOST", "x");
        Assert.Equal(AccountVerifyOutcome.Locked, known.Outcome);
        Assert.Equal(known.Outcome, unknown.Outcome);
        Assert.Equal(known.Wait, unknown.Wait);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("ghost", "x").Outcome);
    }

    [Fact]
    public void Twenty_wrong_sign_ins_anywhere_refuse_every_password_for_fifteen_minutes()
    {
        var accounts = Make();
        Assert.True(accounts.Create("mum", Good).Ok);
        for (var i = 0; i < WebAccounts.GlobalMaxWrong; i++)
        {
            Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("ghost" + i, "x").Outcome);
        }

        var refused = accounts.Verify("mum", Good);
        Assert.Equal(AccountVerifyOutcome.Locked, refused.Outcome);
        Assert.InRange(refused.Wait, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(AccountVerifyOutcome.Ok, accounts.Verify("mum", Good).Outcome);
    }

    [Fact]
    public void Remove_and_change_password_raise_events_and_the_old_password_stops_working()
    {
        var accounts = Make();
        var ended = new List<string?>();
        var changed = 0;
        accounts.AccountEnded += ended.Add;
        accounts.Changed += () => changed++;
        Assert.True(accounts.Create("mum", Good).Ok);
        Assert.True(accounts.Create("dad", Good).Ok);
        Assert.Equal(2, changed);
        Assert.Empty(ended);

        Assert.True(accounts.ChangePassword("MUM", "a brand new one").Ok);
        Assert.Equal(["mum"], ended);
        Assert.Equal(AccountVerifyOutcome.Wrong, accounts.Verify("mum", Good).Outcome);
        Assert.Equal(AccountVerifyOutcome.Ok, accounts.Verify("mum", "a brand new one").Outcome);

        Assert.True(accounts.Remove("dad"));
        Assert.False(accounts.Remove("dad"));
        Assert.Equal(["mum", "dad"], ended);
        Assert.Equal(["mum"], accounts.List());
        Assert.True(accounts.Remove("mum"));
        Assert.Equal(AccountsState.None, accounts.State());
    }

    [Fact]
    public void Only_first_is_refused_once_an_account_exists()
    {
        var accounts = Make();
        Assert.True(accounts.Create("mum", Good, onlyFirst: true).Ok);
        Assert.Equal(AccountCreateOutcome.AccountsExist, accounts.Create("dad", Good, onlyFirst: true).Outcome);
    }

    [Fact]
    public void Start_over_renames_the_broken_file_keeping_its_content()
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.AccountsFile, "broken {{{");
        var accounts = Make();
        Assert.Equal(AccountsState.Unreadable, accounts.State());
        Assert.True(accounts.StartOver());
        Assert.False(File.Exists(Paths.AccountsFile));
        var moved = Assert.Single(Directory.GetFiles(Paths.Directory, "accounts.json.broken-*"));
        Assert.Equal("broken {{{", File.ReadAllText(moved));
        Assert.Equal(AccountsState.None, accounts.State());
        // Nothing to start over from now, and a healthy file is never set aside.
        Assert.False(accounts.StartOver());
        Assert.True(accounts.Create("mum", Good).Ok);
        Assert.False(accounts.StartOver());
        Assert.True(File.Exists(Paths.AccountsFile));
    }
}

/// <summary>Web accounts (0.6.10): the service rules around sign-in and sessions.</summary>
public class WebAccountsServiceTests : IDisposable
{
    private const string Good = "correct horse battery";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-accsvc-");
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Delete(true);

    private async Task<(WebSettingsService Web, PinStore Pin)> Make()
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") }, _clock);
        Assert.True(pin.Create("1234"));
        var paths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        var web = new WebSettingsService(paths, pin, new FakeDoor(), _clock, 8099, () => "192.168.1.50", new FixedHostName("couchbox2"), new WebAccounts(paths, _clock, 100_000));
        await web.TurnOnAsync();
        return (web, pin);
    }

    private static string Bootstrap(WebSettingsService web)
    {
        var result = web.SignIn("1234", web.Code.Current().Code);
        Assert.Equal(SignInOutcome.Ok, result.Outcome);
        Assert.True(web.Sessions.Get(result.Token)!.Setup);
        return result.Token!;
    }

    [Fact]
    public async Task Pin_and_code_are_refused_once_an_account_exists_or_the_file_is_unreadable()
    {
        var (web, _) = await Make();
        Assert.True(web.Accounts.Create("mum", Good).Ok);
        Assert.Equal(SignInOutcome.UseAccount, web.SignIn("1234", web.Code.Current().Code).Outcome);

        File.WriteAllText(Path.Combine(_dir.FullName, "web", "accounts.json"), "garbage");
        Assert.Equal(AccountsState.Unreadable, web.Accounts.State());
        Assert.Equal(SignInOutcome.UseAccount, web.SignIn("1234", web.Code.Current().Code).Outcome);
        Assert.Equal(SignInOutcome.Wrong, web.SignInAccount("mum", Good).Outcome);
    }

    [Fact]
    public async Task The_first_account_turns_the_setup_session_into_a_normal_one_with_a_new_token()
    {
        var (web, _) = await Make();
        var setup = Bootstrap(web);
        Assert.Equal(FirstAccountOutcome.Invalid, web.CreateFirstAccount(setup, "mum", "short").Outcome);
        var made = web.CreateFirstAccount(setup, "Mum", Good);
        Assert.Equal(FirstAccountOutcome.Ok, made.Outcome);
        Assert.NotEqual(setup, made.Token);
        Assert.Null(web.Sessions.Get(setup));
        var info = web.Sessions.Get(made.Token);
        Assert.Equal(new WebSessionInfo("Mum", false), info);
        // A normal session can not make "the first account".
        Assert.Equal(FirstAccountOutcome.NotSetup, web.CreateFirstAccount(made.Token, "dad", Good).Outcome);
    }

    [Fact]
    public async Task If_an_account_appears_meanwhile_the_setup_session_ends_and_nothing_is_made()
    {
        var (web, _) = await Make();
        var setup = Bootstrap(web);
        Assert.True(web.Accounts.Create("tvmade", Good).Ok);
        Assert.Null(web.Sessions.Get(setup));
        Assert.NotEqual(FirstAccountOutcome.Ok, web.CreateFirstAccount(setup, "mum", Good).Outcome);
        Assert.Equal(["tvmade"], web.Accounts.List());
    }

    [Fact]
    public async Task Sessions_end_on_remove_password_change_turn_off_and_pin_change_and_only_for_that_account()
    {
        var (web, pin) = await Make();
        Assert.True(web.Accounts.Create("mum", Good).Ok);
        Assert.True(web.Accounts.Create("dad", Good).Ok);
        string Sign(string name) => web.SignInAccount(name, Good).Token!;

        var mum = Sign("mum");
        var dad = Sign("dad");
        Assert.True(web.Accounts.ChangePassword("mum", "a brand new one").Ok);
        Assert.Null(web.Sessions.Get(mum));
        Assert.NotNull(web.Sessions.Get(dad));

        var dad2 = Sign("DAD");
        Assert.True(web.Accounts.Remove("dad"));
        Assert.Null(web.Sessions.Get(dad));
        Assert.Null(web.Sessions.Get(dad2));

        var mum2 = web.SignInAccount("mum", "a brand new one").Token!;
        Assert.True(web.Accounts.Create("kid", Good).Ok);
        Assert.NotNull(web.Sessions.Get(mum2));
        Assert.Equal(PinResult.Correct, pin.Change("1234", "4321"));
        Assert.Null(web.Sessions.Get(mum2));

        var mum3 = web.SignInAccount("mum", "a brand new one").Token!;
        await web.TurnOffAsync();
        Assert.Null(web.Sessions.Get(mum3));
    }

    [Fact]
    public async Task The_tv_snapshot_shows_the_code_only_while_there_are_no_accounts()
    {
        var (web, _) = await Make();
        Assert.NotNull(web.Snapshot().Code);
        Assert.False(web.Snapshot().UseAccounts);
        Assert.True(web.Accounts.Create("mum", Good).Ok);
        var with = web.Snapshot();
        Assert.Null(with.Code);
        Assert.True(with.UseAccounts);
        var model = new WebSettingsPageModel(web);
        Assert.False(model.ShowCode);
        Assert.Equal("Sign in with a web account username and password.", model.UseAccountsLine);
        Assert.True(web.Accounts.Remove("mum"));
        Assert.NotNull(web.Snapshot().Code);
    }

    [Fact]
    public async Task Password_sign_in_gives_one_generic_answer_and_a_lockout_for_known_and_unknown_names()
    {
        var (web, _) = await Make();
        Assert.True(web.Accounts.Create("mum", Good).Ok);
        Assert.Equal(SignInOutcome.Wrong, web.SignInAccount("mum", "nope nope nope").Outcome);
        Assert.Equal(SignInOutcome.Wrong, web.SignInAccount("ghost", "nope nope nope").Outcome);
        for (var i = 0; i < 5; i++)
        {
            web.SignInAccount("mum", "nope nope nope");
            web.SignInAccount("ghost", "nope nope nope");
        }

        Assert.Equal(SignInOutcome.AccountLocked, web.SignInAccount("mum", Good).Outcome);
        Assert.Equal(SignInOutcome.AccountLocked, web.SignInAccount("ghost", Good).Outcome);
    }
}

/// <summary>Web accounts (0.6.10): the TV pages.</summary>
public class WebAccountsPageTests : TestContext
{
    private const string Good = "correct horse battery";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-accpage-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private WebSettingsService MakeWeb()
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        var paths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        return new WebSettingsService(paths, pin, new FakeDoor(), port: 8099, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox3"), accounts: new WebAccounts(paths, null, 100_000));
    }

    /// <summary>Open the field's keyboard, type with a physical keyboard, and press Done.</summary>
    private static void Fill(AccountsPageModel m, string text)
    {
        Assert.Equal(AccountsPageModel.FieldId, m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.NotNull(m.Keyboard);
        while (m.Keyboard!.Text.Length > 0)
        {
            m.Keyboard.TypeFromKeyboard("Backspace");
        }

        foreach (var c in text)
        {
            Assert.True(m.HandleText(c.ToString()));
        }

        Assert.True(m.Keyboard!.TypeFromKeyboard("Backspace"));
        Assert.True(m.Keyboard.TypeFromKeyboard(text[^1].ToString()));
        // Done is the last key on the last row.
        m.ClickKey(m.Keyboard.Rows.Count - 1, m.Keyboard.Rows[^1].Count - 1);
        Assert.Null(m.Keyboard);
        Assert.Equal(AccountsPageModel.NextId, m.FocusId);
    }

    [Fact]
    public async Task Web_settings_moves_between_two_buttons_and_accounts_opens_the_accounts_page()
    {
        var web = MakeWeb();
        var opened = 0;
        var model = new WebSettingsPageModel(web, () => opened++);
        Assert.Equal(WebSettingsPageModel.ToggleButton, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(WebSettingsPageModel.AccountsButton, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(WebSettingsPageModel.AccountsButton, model.Focus);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.Equal(1, opened);
        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(WebSettingsPageModel.ToggleButton, model.Focus);
        Assert.False(model.Handle(NavCommand.Back));
        await Task.CompletedTask;
    }

    [Fact]
    public void Back_from_the_accounts_list_returns_to_web_settings_and_home_goes_home()
    {
        var web = MakeWeb();
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/web/accounts");
        Assert.Equal(LauncherScreen.WebAccounts, nav.Screen);
        Assert.Equal("/settings/web/accounts", nav.Path);
        nav.Page = new AccountsPageModel(web.Accounts);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.WebSettings, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        // From the accounts page, Go(Home) is Home at once.
        nav.SyncFromPath("/settings/web/accounts");
        nav.Go(LauncherScreen.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Add_an_account_username_then_password_then_again_with_dots_and_errors_in_plain_words()
    {
        var web = MakeWeb();
        var m = new AccountsPageModel(web.Accounts);
        Assert.Equal(AccountsPageModel.AddId, m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.Username, m.View);

        // Nothing typed yet.
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Select);
        Assert.Equal("Type a username.", m.FieldError);
        m.Handle(NavCommand.Up);
        Fill(m, "bad name");
        m.Handle(NavCommand.Select);
        Assert.Contains("Use only letters", m.FieldError);
        m.Handle(NavCommand.Up);
        Fill(m, "Mum");
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.Password, m.View);

        Fill(m, "short");
        Assert.Equal("•••••", m.FieldText);
        m.Handle(NavCommand.Select);
        Assert.Contains("at least 8", m.FieldError);
        m.Handle(NavCommand.Up);
        Fill(m, Good);
        Assert.DoesNotContain("correct", m.FieldText);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.Confirm, m.View);

        Fill(m, "something else");
        m.Handle(NavCommand.Select);
        Assert.Contains("don't match", m.FieldError);
        Assert.Equal(AccountsView.Confirm, m.View);
        m.Handle(NavCommand.Up);
        Fill(m, Good);
        m.Handle(NavCommand.Select);

        Assert.Equal(AccountsView.List, m.View);
        Assert.Equal("Account added.", m.Notice);
        Assert.Equal(["Mum"], m.Names);
        Assert.Equal(AccountVerifyOutcome.Ok, web.Accounts.Verify("mum", Good).Outcome);
    }

    [Fact]
    public void Back_goes_up_one_step_at_a_time_and_finally_leaves_the_page()
    {
        var m = new AccountsPageModel(MakeWeb().Accounts);
        m.Handle(NavCommand.Select);
        Fill(m, "Mum");
        m.Handle(NavCommand.Select);
        Fill(m, Good);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.Confirm, m.View);
        Assert.True(m.Handle(NavCommand.Back));
        Assert.Equal(AccountsView.Password, m.View);
        Assert.True(m.Handle(NavCommand.Back));
        Assert.Equal(AccountsView.Username, m.View);
        // Esc with the keyboard open only closes it.
        m.Handle(NavCommand.Select);
        Assert.NotNull(m.Keyboard);
        Assert.True(m.Handle(NavCommand.Back));
        Assert.Null(m.Keyboard);
        Assert.Equal(AccountsView.Username, m.View);
        Assert.True(m.Handle(NavCommand.Back));
        Assert.Equal(AccountsView.List, m.View);
        Assert.False(m.Handle(NavCommand.Back));
    }

    [Fact]
    public void A_name_that_is_taken_is_refused_on_the_username_step()
    {
        var web = MakeWeb();
        Assert.True(web.Accounts.Create("Mum", Good).Ok);
        var m = new AccountsPageModel(web.Accounts);
        // Items: Change, Remove, Add: focus is on Change (first); move to Add.
        Assert.Equal(AccountsPageModel.ChangePrefix + "Mum", m.FocusId);
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Down);
        Assert.Equal(AccountsPageModel.AddId, m.FocusId);
        m.Handle(NavCommand.Select);
        Fill(m, "MUM");
        m.Handle(NavCommand.Select);
        Assert.Equal("That username is already used.", m.FieldError);
    }

    [Fact]
    public void Change_password_asks_twice_and_the_old_password_stops_working()
    {
        var web = MakeWeb();
        Assert.True(web.Accounts.Create("Mum", Good).Ok);
        var m = new AccountsPageModel(web.Accounts);
        Assert.Equal(AccountsPageModel.ChangePrefix + "Mum", m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.ChangePassword, m.View);
        Fill(m, "a brand new one");
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.ChangeConfirm, m.View);
        Fill(m, "a brand new one");
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.List, m.View);
        Assert.Equal("Password changed.", m.Notice);
        Assert.Equal(AccountVerifyOutcome.Wrong, web.Accounts.Verify("Mum", Good).Outcome);
        Assert.Equal(AccountVerifyOutcome.Ok, web.Accounts.Verify("Mum", "a brand new one").Outcome);
    }

    [Fact]
    public void Remove_asks_first_and_keep_it_is_the_safe_default()
    {
        var web = MakeWeb();
        Assert.True(web.Accounts.Create("Mum", Good).Ok);
        var m = new AccountsPageModel(web.Accounts);
        m.Handle(NavCommand.Down);
        Assert.Equal(AccountsPageModel.RemovePrefix + "Mum", m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.Remove, m.View);
        Assert.Equal(AccountsPageModel.NoId, m.FocusId);
        m.Handle(NavCommand.Select); // Keep it
        Assert.Equal(["Mum"], web.Accounts.List());
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Select);
        m.Handle(NavCommand.Down);
        Assert.Equal(AccountsPageModel.YesId, m.FocusId);
        m.Handle(NavCommand.Select);
        Assert.Empty(web.Accounts.List());
        Assert.Equal("Account removed.", m.Notice);
    }

    [Fact]
    public void An_unreadable_file_offers_only_start_over_after_a_confirm()
    {
        var web = MakeWeb();
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "web"));
        File.WriteAllText(Path.Combine(_dir.FullName, "web", "accounts.json"), "broken");
        var m = new AccountsPageModel(web.Accounts);
        Assert.True(m.Unreadable);
        Assert.Equal([AccountsPageModel.StartOverId], m.Items.Select(i => i.Id));
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.StartOver, m.View);
        Assert.True(File.Exists(Path.Combine(_dir.FullName, "web", "accounts.json")));
        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Select);
        Assert.Equal(AccountsView.List, m.View);
        Assert.False(m.Unreadable);
        Assert.False(File.Exists(Path.Combine(_dir.FullName, "web", "accounts.json")));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir.FullName, "web"), "accounts.json.broken-*"));
    }

    [Fact]
    public void The_accounts_page_renders_the_list_and_the_web_settings_page_has_two_buttons()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var web = MakeWeb();
        Assert.True(web.Accounts.Create("Mum", Good).Ok);
        Services.AddSingleton(web);

        var settings = RenderComponent<SettingsWeb>();
        Assert.Equal(["Turn on", "Accounts"], settings.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray());

        var page = RenderComponent<SettingsWebAccounts>();
        Assert.Contains("Mum", page.Markup);
        Assert.Contains("Change password", page.Markup);
        Assert.Contains("Add an account", page.Markup);
        Assert.DoesNotContain(Good, page.Markup);
    }
}

/// <summary>Web accounts (0.6.10): the file is never collected, and the image keeps its folder private.</summary>
public class WebAccountsImageTests
{
    [Fact]
    public void No_diagnostics_debug_crash_or_status_code_mentions_the_web_settings_folder_or_accounts_file()
    {
        var root = CollectorHarness.RepoRoot();
        var files = Directory.GetFiles(Path.Combine(root, "src/Couchbox.Launcher/Diagnostics"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox"), "*", SearchOption.TopDirectoryOnly));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("accounts.json", text);
            Assert.DoesNotContain("websettings", text);
        }

        // The disk installer copies a fixed list of folders; the web settings folder is not in it.
        var install = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/install-disk"));
        Assert.Contains("for dir in keys share pin chromium network mounts bluetooth; do", install);
    }

    [Fact]
    public void The_web_settings_folder_is_owned_by_the_launcher_user_and_private()
    {
        var tmpfiles = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/websettings 0700 couch couch -", tmpfiles);
        Assert.Contains("Z /var/lib/couchbox/websettings - couch couch -", tmpfiles);
    }
}
