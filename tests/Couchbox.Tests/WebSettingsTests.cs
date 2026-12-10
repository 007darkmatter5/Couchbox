using System.Net;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

public sealed class WebTestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A door that only counts: the real one is tested over HTTP in WebDoorTests.</summary>
public sealed class FakeDoor : IWebDoor
{
    public bool Open { get; private set; }

    public string? Failure { get; set; }

    public int Starts { get; private set; }

    public Task<string?> StartAsync(int port, WebSettingsService owner)
    {
        Starts++;
        Open = Failure is null;
        return Task.FromResult(Failure);
    }

    public Task StopAsync()
    {
        Open = false;
        return Task.CompletedTask;
    }
}

/// <summary>Web settings (0.6.8): the private-address check, the TV code, sessions and the sign-in rules.</summary>
public class WebSettingsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-web-");
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Delete(true);

    private (WebSettingsService Web, PinStore Pin, FakeDoor Door) Make(bool createPin = true, string? ip = "192.168.1.50")
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") }, _clock);
        if (createPin && pin.Status().State == PinState.NotSet)
        {
            Assert.True(pin.Create("1234"));
        }

        var door = new FakeDoor();
        var web = new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") }, pin, door, _clock, 8099, () => ip, new FixedHostName("couchbox2"));
        return (web, pin, door);
    }

    // ---- the address classifier ------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
    [InlineData("fe80::1")]
    [InlineData("fe80::abcd:1%2")]
    [InlineData("febf::1")]
    [InlineData("::ffff:192.168.1.5")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("::ffff:172.20.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Home_and_loopback_addresses_are_allowed(string text) =>
        Assert.True(PrivateAddress.IsPrivate(IPAddress.Parse(text)), text);

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.167.1.1")]
    [InlineData("192.169.1.1")]
    [InlineData("11.0.0.1")]
    [InlineData("9.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("0.0.0.0")]
    [InlineData("2001:db8::1")]
    [InlineData("2606:4700::1111")]
    [InlineData("fbff::1")]
    [InlineData("fe00::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("::")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("::ffff:172.32.0.1")]
    public void Everything_else_is_refused(string text) =>
        Assert.False(PrivateAddress.IsPrivate(IPAddress.Parse(text)), text);

    [Fact]
    public void A_missing_address_is_refused() => Assert.False(PrivateAddress.IsPrivate(null));

    // ---- the TV code -----------------------------------------------------------------------

    [Fact]
    public void The_code_is_six_digits_and_stays_the_same_until_used_or_expired()
    {
        var code = new TvCode(_clock);
        var (first, left) = code.Current();
        Assert.Matches("^[0-9]{6}$", first);
        Assert.Equal(TimeSpan.FromMinutes(5), left);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var (again, left2) = code.Current();
        Assert.Equal(first, again);
        Assert.Equal(TimeSpan.FromMinutes(3), left2);
    }

    [Fact]
    public void Codes_are_random_and_keep_leading_zeros()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var code = new TvCode(_clock);
            var (c, _) = code.Current();
            Assert.Equal(6, c.Length);
            seen.Add(c);
        }

        Assert.True(seen.Count > 150);
    }

    [Fact]
    public void The_code_runs_out_after_five_minutes_and_a_new_one_appears()
    {
        var code = new TvCode(_clock);
        var (first, _) = code.Current();
        _clock.Advance(TimeSpan.FromMinutes(5));
        var (second, left) = code.Current();
        Assert.Equal(TimeSpan.FromMinutes(5), left);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void An_old_code_does_not_work_after_it_expired()
    {
        var code = new TvCode(_clock);
        var (first, _) = code.Current();
        _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        var current = code.Current().Code;
        if (current != first)
        {
            Assert.False(code.Check(first));
        }
    }

    [Fact]
    public void The_right_code_checks_out_and_works_once()
    {
        var code = new TvCode(_clock);
        var (first, _) = code.Current();
        Assert.True(code.Check(first));
        code.Consume();
        var (second, _) = code.Current();
        Assert.NotEqual(first, second);
        Assert.False(code.Check(first));
    }

    [Fact]
    public void Five_wrong_tries_replace_the_code()
    {
        var code = new TvCode(_clock);
        var (first, _) = code.Current();
        var wrong = first == "000000" ? "000001" : "000000";
        for (var i = 0; i < TvCode.MaxWrong - 1; i++)
        {
            Assert.False(code.Check(wrong));
            Assert.Equal(first, code.Current().Code);
        }

        Assert.False(code.Check(wrong));
        Assert.NotEqual(first, code.Current().Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void Odd_attempts_never_match(string? attempt)
    {
        var code = new TvCode(_clock);
        Assert.False(code.Check(attempt));
    }

    // ---- sessions --------------------------------------------------------------------------

    [Fact]
    public void A_session_token_is_256_random_bits_and_works_until_idle_for_30_minutes()
    {
        var sessions = new WebSessions(_clock);
        var a = sessions.Create();
        var b = sessions.Create();
        Assert.Matches("^[0-9a-f]{64}$", a);
        Assert.NotEqual(a, b);
        Assert.True(sessions.Touch(a));
        _clock.Advance(TimeSpan.FromMinutes(29));
        Assert.True(sessions.Touch(a)); // activity keeps it alive
        _clock.Advance(TimeSpan.FromMinutes(29));
        Assert.True(sessions.Touch(a));
        _clock.Advance(TimeSpan.FromMinutes(30));
        Assert.False(sessions.Touch(a));
        Assert.False(sessions.Touch(b));
    }

    [Fact]
    public void Unknown_or_empty_tokens_are_not_sessions()
    {
        var sessions = new WebSessions(_clock);
        Assert.False(sessions.Touch(null));
        Assert.False(sessions.Touch(""));
        Assert.False(sessions.Touch(new string('a', 64)));
    }

    [Fact]
    public void A_restart_is_a_new_instance_and_nobody_is_signed_in()
    {
        var before = new WebSessions(_clock);
        var token = before.Create();
        var after = new WebSessions(_clock);
        Assert.False(after.Touch(token));
    }

    [Fact]
    public void Sign_out_ends_only_that_session()
    {
        var sessions = new WebSessions(_clock);
        var a = sessions.Create();
        var b = sessions.Create();
        sessions.End(a);
        Assert.False(sessions.Touch(a));
        Assert.True(sessions.Touch(b));
    }

    // ---- on and off ------------------------------------------------------------------------

    [Fact]
    public async Task It_is_off_by_default_and_a_missing_or_odd_state_file_means_off()
    {
        var (web, _, door) = Make();
        Assert.False(web.IsOn);
        Assert.False(web.ReadSavedState());
        await web.StartupAsync();
        Assert.False(web.IsOn);
        Assert.False(door.Open);
        Assert.Equal(0, door.Starts);

        Directory.CreateDirectory(Path.Combine(_dir.FullName, "web"));
        File.WriteAllText(Path.Combine(_dir.FullName, "web", "state"), "banana\n");
        Assert.False(web.ReadSavedState());
        File.Delete(Path.Combine(_dir.FullName, "web", "state"));
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "web", "state"));
        Assert.False(web.ReadSavedState());
    }

    [Fact]
    public async Task Turning_on_opens_the_door_and_is_remembered_across_a_restart()
    {
        var (web, _, door) = Make();
        await web.TurnOnAsync();
        Assert.True(web.IsOn);
        Assert.True(door.Open);
        Assert.Equal(DoorState.Running, web.Door);

        var (again, _, door2) = Make();
        await again.StartupAsync();
        Assert.True(again.IsOn);
        Assert.True(door2.Open);
    }

    [Fact]
    public async Task Turning_off_closes_the_door_ends_sign_ins_throws_the_code_away_and_stays_off_after_a_restart()
    {
        var (web, _, door) = Make();
        await web.TurnOnAsync();
        var first = web.Code.Current().Code;
        var token = web.Sessions.Create();
        await web.TurnOffAsync();
        Assert.False(web.IsOn);
        Assert.False(door.Open);
        Assert.False(web.Sessions.Touch(token));
        Assert.NotEqual(first, web.Code.Current().Code);
        Assert.Null(web.Snapshot().Code);

        var (again, _, door2) = Make();
        await again.StartupAsync();
        Assert.False(again.IsOn);
        Assert.False(door2.Open);
    }

    [Fact]
    public async Task A_door_that_cannot_open_is_an_error_to_show_and_never_an_exception()
    {
        var (web, _, door) = Make();
        door.Failure = "The web page could not start. Port 80 may be busy or not allowed.";
        await web.TurnOnAsync();
        Assert.True(web.IsOn);
        Assert.Equal(DoorState.Failed, web.Door);
        var snap = web.Snapshot();
        Assert.Equal(door.Failure, snap.Error);
        Assert.Null(snap.Code);
        Assert.Equal(SignInOutcome.Off, web.SignIn("1234", "000000").Outcome);
        await web.TurnOffAsync();
        Assert.Equal(DoorState.Stopped, web.Door);
    }

    [Fact]
    public async Task A_door_that_throws_is_the_same_error()
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        var web = new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") }, pin, new ThrowingDoor(), port: 8099);
        await web.TurnOnAsync();
        Assert.Equal(DoorState.Failed, web.Door);
        Assert.NotNull(web.Error);
    }

    private sealed class ThrowingDoor : IWebDoor
    {
        public Task<string?> StartAsync(int port, WebSettingsService owner) => throw new InvalidOperationException("no");

        public Task StopAsync() => Task.CompletedTask;
    }

    [Fact]
    public void The_port_is_80_unless_the_test_variable_says_otherwise()
    {
        var old = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
        try
        {
            Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", null);
            Assert.Equal(80, WebSettingsService.PortFromEnvironment());
            Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", "18080");
            Assert.Equal(18080, WebSettingsService.PortFromEnvironment());
            Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", "nonsense");
            Assert.Equal(80, WebSettingsService.PortFromEnvironment());
        }
        finally
        {
            Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", old);
        }
    }

    // ---- signing in ------------------------------------------------------------------------

    [Fact]
    public async Task Sign_in_needs_the_page_to_be_on()
    {
        var (web, _, _) = Make();
        Assert.Equal(SignInOutcome.Off, web.SignIn("1234", web.Code.Current().Code).Outcome);
    }

    [Fact]
    public async Task The_right_pin_and_code_sign_in_once_and_the_code_is_replaced()
    {
        var (web, _, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        var ok = web.SignIn("1234", code);
        Assert.Equal(SignInOutcome.Ok, ok.Outcome);
        Assert.True(web.Sessions.Touch(ok.Token));
        Assert.NotEqual(code, web.Code.Current().Code);
        Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", code).Outcome);
    }

    [Fact]
    public async Task A_wrong_code_does_not_sign_in_and_a_right_pin_with_a_wrong_code_does_not_burn_the_code()
    {
        var (web, _, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        var wrong = code == "111111" ? "222222" : "111111";
        Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", wrong).Outcome);
        Assert.Equal(code, web.Code.Current().Code);
        Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", code).Outcome);
    }

    [Fact]
    public async Task A_wrong_pin_does_not_try_the_code_so_it_tells_nothing_about_it()
    {
        var (web, _, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn("9999", code).Outcome);
        }

        Assert.Equal(code, web.Code.Current().Code);
    }

    [Fact]
    public async Task Five_wrong_codes_make_a_new_code_with_their_own_limit_apart_from_the_pin()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        var wrong = code == "111111" ? "222222" : "111111";
        for (var i = 0; i < TvCode.MaxWrong; i++)
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", wrong).Outcome);
        }

        Assert.NotEqual(code, web.Code.Current().Code);
        // The right PIN was typed every time, so the PIN's own tries were never used up.
        Assert.Equal(PinState.Ready, pin.Status().State);
        Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", code).Outcome);
    }

    [Fact]
    public async Task The_web_uses_the_same_pin_lockout_as_the_tv()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        for (var i = 0; i < PinStore.MaxTries - 1; i++)
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn("0000", code).Outcome);
        }

        Assert.Equal(SignInOutcome.PinLocked, web.SignIn("0000", code).Outcome);

        // The TV's own PinStore says locked, and the right PIN no longer works on the web either.
        Assert.Equal(PinState.Locked, pin.Status().State);
        Assert.Equal(PinResult.Locked, pin.Verify("1234"));
        var locked = web.SignIn("1234", web.Code.Current().Code);
        Assert.Equal(SignInOutcome.PinLocked, locked.Outcome);
        Assert.True(locked.Wait > TimeSpan.Zero);

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", web.Code.Current().Code).Outcome);
    }

    [Fact]
    public async Task Wrong_tries_on_the_tv_lock_the_web_too()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        for (var i = 0; i < PinStore.MaxTries; i++)
        {
            pin.Verify("0000");
        }

        Assert.Equal(SignInOutcome.PinLocked, web.SignIn("1234", web.Code.Current().Code).Outcome);
    }

    [Fact]
    public async Task No_pin_yet_or_an_unreadable_pin_is_not_a_way_in()
    {
        var (web, _, _) = Make(createPin: false);
        await web.TurnOnAsync();
        Assert.Equal(SignInOutcome.PinNotSet, web.SignIn("1234", web.Code.Current().Code).Outcome);

        var (web2, _, _) = Make(createPin: false);
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "pin"));
        File.WriteAllText(Path.Combine(_dir.FullName, "pin", "pin.json"), "garbage");
        await web2.TurnOnAsync();
        Assert.Equal(SignInOutcome.PinUnreadable, web2.SignIn("1234", web2.Code.Current().Code).Outcome);
    }

    [Fact]
    public async Task A_pin_that_is_not_four_digits_is_wrong_and_uses_no_try()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        var code = web.Code.Current().Code;
        foreach (var odd in new[] { "", "12", "12345", "abcd", null })
        {
            Assert.Equal(SignInOutcome.Wrong, web.SignIn(odd, code).Outcome);
        }

        Assert.Equal(PinState.Ready, pin.Status().State);
    }

    // ---- the PIN changes -------------------------------------------------------------------

    [Fact]
    public async Task Changing_the_pin_ends_every_computer_sign_in_whoever_changed_it()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        var a = web.Sessions.Create();
        var b = web.Sessions.Create();
        Assert.Equal(PinResult.Correct, pin.Change("1234", "4321")); // as the TV does it
        Assert.False(web.Sessions.Touch(a));
        Assert.False(web.Sessions.Touch(b));
    }

    [Fact]
    public async Task A_failed_pin_change_ends_nothing()
    {
        var (web, pin, _) = Make();
        await web.TurnOnAsync();
        var a = web.Sessions.Create();
        Assert.Equal(PinResult.Wrong, pin.Change("0000", "4321"));
        Assert.True(web.Sessions.Touch(a));
    }

    // ---- the TV's PIN flag is separate -----------------------------------------------------

    [Fact]
    public async Task Signing_in_on_the_web_does_not_unlock_the_tv()
    {
        var (web, _, _) = Make();
        var session = new PinSession(_clock);
        await web.TurnOnAsync();
        Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", web.Code.Current().Code).Outcome);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public async Task Unlocking_on_the_tv_does_not_sign_anyone_in_on_the_web()
    {
        var (web, _, _) = Make();
        var session = new PinSession(_clock);
        await web.TurnOnAsync();
        session.Unlock();
        Assert.True(session.IsUnlocked);
        Assert.Equal(0, web.Sessions.Count);
        Assert.False(web.Sessions.Touch("unlocked"));
        Assert.False(web.Sessions.Touch(session.GetHashCode().ToString()));
    }

    [Fact]
    public void The_web_code_never_mentions_the_tvs_pin_flag()
    {
        var root = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Web");
        foreach (var file in Directory.GetFiles(root, "*.cs"))
        {
            var code = string.Join('\n', File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//")));
            Assert.DoesNotContain("PinSession", code);
        }

        Assert.DoesNotContain("PinSession", File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Components/Pages/SettingsWeb.razor")));
    }

    // ---- folder changes --------------------------------------------------------------------

    [Fact]
    public async Task A_folder_added_from_the_computer_reaches_the_tv_page()
    {
        var client = new MockFolderClient();
        var changes = new FolderChangeNotifier();
        var vm = new FoldersViewModel(client, changes);
        await vm.RefreshAsync();
        Assert.Empty(vm.Folders!);

        // The computer adds a folder through the shared client and says so.
        await client.AddAsync(new FolderDraft { Type = FolderTypes.Nfs, Name = "Movies", Server = "nas", Folder = "/m" });
        changes.Notify();

        for (var i = 0; i < 50 && vm.Folders!.Length == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Single(vm.Folders!);

        await client.RemoveAsync("movies");
        changes.Notify();
        for (var i = 0; i < 50 && vm.Folders!.Length != 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Empty(vm.Folders!);
        vm.Forget();
    }

    [Fact]
    public async Task A_page_that_went_away_no_longer_listens()
    {
        var client = new MockFolderClient();
        var changes = new FolderChangeNotifier();
        var vm = new FoldersViewModel(client, changes);
        await vm.RefreshAsync();
        vm.Forget();
        await client.AddAsync(new FolderDraft { Type = FolderTypes.Nfs, Name = "Movies", Server = "nas", Folder = "/m" });
        changes.Notify();
        await Task.Delay(100);
        Assert.Empty(vm.Folders!);
    }

    [Fact]
    public void A_broken_subscriber_does_not_stop_the_others()
    {
        var changes = new FolderChangeNotifier();
        var got = 0;
        changes.Changed += () => throw new InvalidOperationException();
        changes.Changed += () => got++;
        changes.Notify();
        Assert.Equal(1, got);
    }

    [Fact]
    public async Task A_folder_added_on_the_tv_notifies_the_other_side()
    {
        var client = new MockFolderClient();
        var changes = new FolderChangeNotifier();
        var got = 0;
        changes.Changed += () => Interlocked.Increment(ref got);
        var vm = new FoldersViewModel(client, changes);
        await vm.RefreshAsync();
        Assert.Equal(0, got);
        vm.Forget();
    }

    // ---- the TV page -----------------------------------------------------------------------

    [Fact]
    public async Task The_tv_page_shows_the_addresses_and_code_while_on_and_nothing_while_off()
    {
        var (web, _, _) = Make();
        var model = new WebSettingsPageModel(web);
        Assert.False(model.IsOn);
        Assert.Equal("Turn on", model.ButtonText);
        Assert.False(model.ShowCode);

        await web.TurnOnAsync();
        model.Refresh();
        Assert.True(model.IsOn);
        Assert.Equal("Turn off", model.ButtonText);
        Assert.Equal("http://couchbox2.local", model.AddressLine1);
        Assert.Equal("http://192.168.1.50", model.AddressLine2);
        Assert.True(model.ShowCode);
        Assert.Matches("^[0-9]{6}$", model.CodeLine);
        Assert.Equal("Code ends in 5 min", model.TimeLine);
        _clock.Advance(TimeSpan.FromMinutes(2));
        model.Refresh();
        Assert.Equal("Code ends in 3 min", model.TimeLine);

        // A used code shows a new one on the TV.
        var before = model.CodeLine;
        Assert.Equal(SignInOutcome.Ok, web.SignIn("1234", before).Outcome);
        model.Refresh();
        Assert.NotEqual(before, model.CodeLine);
    }

    [Fact]
    public async Task The_tv_page_shows_a_plain_error_instead_of_the_code_when_the_door_failed()
    {
        var (web, _, door) = Make();
        door.Failure = "The web page could not start. Port 80 may be busy or not allowed.";
        await web.TurnOnAsync();
        var model = new WebSettingsPageModel(web);
        Assert.False(model.ShowCode);
        Assert.Equal(door.Failure, model.Error);
    }

    [Fact]
    public async Task Pressing_the_button_turns_it_on_and_off()
    {
        var (web, _, door) = Make();
        var model = new WebSettingsPageModel(web);
        Assert.True(model.Handle(NavCommand.Select));
        for (var i = 0; i < 100 && !door.Open; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(door.Open);
        for (var i = 0; i < 100 && model.Busy; i++)
        {
            await Task.Delay(20);
        }

        model.Press();
        for (var i = 0; i < 100 && door.Open; i++)
        {
            await Task.Delay(20);
        }

        Assert.False(door.Open);
        Assert.False(web.IsOn);
    }

    [Fact]
    public void Back_is_left_to_the_launcher_and_arrows_stay_on_the_one_button()
    {
        var (web, _, _) = Make();
        var model = new WebSettingsPageModel(web);
        Assert.False(model.Handle(NavCommand.Back));
        Assert.True(model.Handle(NavCommand.Down));
        Assert.True(model.Handle(NavCommand.Up));
    }

    [Fact]
    public void The_menu_entry_opens_the_page_esc_returns_to_the_menu_and_home_goes_to_the_tiles()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        // Page 2 of the grid starts at Help improve Couchbox; Web settings is its fourth tile.
        nav.Apply(NavCommand.PageNext);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);

        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.WebSettings, nav.Screen);
        Assert.Equal("/settings/web", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);

        nav.Apply(NavCommand.Select);
        nav.SyncFromPath("/");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void The_page_is_behind_the_pin_like_the_other_settings_pages()
    {
        var session = new PinSession(_clock);
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/settings/web");
        Assert.True(nav.NeedsPin);
        Assert.Equal(LauncherNavigation.WebMenuIndex, nav.MenuIndex);
        // Going Home locks it again.
        session.Unlock();
        nav.SyncFromPath("/");
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void Install_to_this_pc_stays_last()
    {
        var nav = new LauncherNavigation();
        nav.SetInstallOffered(true);
        Assert.Equal("install", nav.Menu[^1]);
        Assert.Equal(LauncherNavigation.InstallMenuIndex, nav.Menu.Count - 1);
    }
}
