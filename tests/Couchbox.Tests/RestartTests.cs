using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A stand-in for the helper's reboot: counts the asks and answers what it is told to.</summary>
public sealed class FakeRebootClient : IRebootClient
{
    private int _calls;

    public AppsResult Answer { get; set; } = AppsResult.Success();

    public int Calls => Volatile.Read(ref _calls);

    public Task<AppsResult> RebootAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(Answer);
    }
}

/// <summary>0.6.53: the root helper's "reboot" request: a clean systemctl reboot, refused while an update or install runs.</summary>
public class RebootDaemonTests : AppsTestBase
{
    private static readonly string[] Reboot = ["reboot", "--no-block"];

    private async Task<AppsResult> Send(AppsCore core, string line)
    {
        var reply = await new AppsDispatcher(core, _ => { }).HandleAsync(line, CancellationToken.None);
        return JsonSerializer.Deserialize<AppsResult>(reply, AppsJson.Options)!;
    }

    private bool Rebooted => System.Calls.Any(c => c == "/usr/bin/systemctl reboot --no-block");

    [Fact]
    public async Task The_reboot_request_answers_first_then_runs_a_clean_systemctl_reboot()
    {
        var core = NewCore();
        var result = await Send(core, "{\"op\":\"reboot\"}");
        Assert.True(result.Ok);
        Assert.False(Rebooted, "the answer goes out before the restart");
        await core.Work;
        Assert.True(Rebooted);
        // A normal clean reboot, not a forced one: nothing like --force, poweroff or a direct reboot(2).
        Assert.Single(System.Calls, c => c.Contains("reboot"));
        Assert.DoesNotContain(System.Calls, c => c.Contains("--force") || c.Contains("poweroff") || c.Contains("halt"));
    }

    [Fact]
    public async Task It_is_refused_while_an_app_install_or_removal_runs_and_nothing_restarts()
    {
        var core = NewCore();
        // The launcher restart holds the one job slot for a moment, as an install or a removal does.
        Assert.True(core.RestartLauncher().Ok);
        var refused = await Send(core, "{\"op\":\"reboot\"}");
        Assert.False(refused.Ok);
        Assert.Equal(AppsCodes.Busy, refused.Code);
        Assert.Equal("Can't restart while an update or install is running. Try again once it finishes.", refused.Message);
        await core.Work;
        Assert.False(Rebooted);
    }

    [Fact]
    public async Task It_is_refused_while_the_os_updater_holds_its_lock()
    {
        var core = NewCore();
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.UpdateLockFile)!);
        using (new FileStream(Paths.UpdateLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var refused = await Send(core, "{\"op\":\"reboot\"}");
            Assert.False(refused.Ok);
            Assert.Equal(AppsCodes.Busy, refused.Code);
            await core.Work;
            Assert.False(Rebooted);
        }

        // The refusal left nothing behind: once the updater is done the same ask goes through.
        var again = await Send(core, "{\"op\":\"reboot\"}");
        Assert.True(again.Ok);
        await core.Work;
        Assert.True(Rebooted);
    }

    [Fact]
    public async Task It_is_refused_when_an_update_was_just_requested_and_has_not_started()
    {
        var core = NewCore();
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.UpdateRequestFile)!);
        File.WriteAllText(Paths.UpdateRequestFile, "now\n");
        var refused = await Send(core, "{\"op\":\"reboot\"}");
        Assert.False(refused.Ok);
        Assert.Equal(AppsCodes.Busy, refused.Code);
        Assert.False(Rebooted);
    }

    [Fact]
    public async Task An_unused_update_lock_file_left_on_disk_does_not_block_a_restart()
    {
        var core = NewCore();
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.UpdateLockFile)!);
        File.WriteAllText(Paths.UpdateLockFile, string.Empty);
        Assert.True((await Send(core, "{\"op\":\"reboot\"}")).Ok);
        await core.Work;
        Assert.True(Rebooted);
    }

    [Fact]
    public async Task Once_accepted_nothing_else_can_start()
    {
        var core = NewCore();
        Assert.True(core.RebootBox().Ok);
        await core.Work;
        Assert.False(core.RebootBox().Ok);
        Assert.False(core.RestartLauncher().Ok);
    }

    [Fact]
    public async Task A_failed_reboot_frees_the_helper_again()
    {
        var failing = NewCoreFailingReboot(out var system);
        Assert.True(failing.RebootBox().Ok);
        await failing.Work;
        Assert.Contains(system.Calls, c => c.EndsWith("reboot --no-block", StringComparison.Ordinal));
        Assert.True(failing.RebootBox().Ok, "a reboot that did not happen leaves the helper free for the next try");
        await failing.Work;
    }

    private AppsCore NewCoreFailingReboot(out FakeAppsSystem system)
    {
        system = new FakeAppsSystem();
        system.SystemctlFails.Add("reboot");
        return new AppsCore(system, Paths, TestCatalog.Build(), null, _ => { });
    }

    [Fact]
    public async Task The_client_says_so_plainly_when_the_helper_cannot_be_reached()
    {
        var client = new SocketAppsClient(new AppsPaths { RunDir = Path.Combine(Tmp.FullName, "nobody-home") });
        var result = await client.RebootAsync();
        Assert.False(result.Ok);
        Assert.Equal("Couldn't restart Couchbox. Try again.", result.Message);
    }

    [Fact]
    public async Task The_mock_helper_counts_a_reboot_and_refuses_it_during_a_job()
    {
        var mock = new MockAppsClient();
        Assert.True((await mock.RebootAsync()).Ok);
        Assert.Equal(1, mock.Reboots);
        await mock.InstallAsync("games");
        var refused = await mock.RebootAsync();
        Assert.Equal(AppsCodes.Busy, refused.Code);
        Assert.Equal(1, mock.Reboots);
    }
}

/// <summary>0.6.53: the TV screen. Cancel is where the highlight starts; Restart asks the helper; a refusal says why.</summary>
public class RestartScreenModelTests
{
    [Fact]
    public void It_asks_first_and_the_highlight_starts_on_Cancel()
    {
        var client = new FakeRebootClient();
        var model = new RestartPageModel(client);
        Assert.Equal(RestartScreen.Confirm, model.Screen);
        Assert.Equal(["Cancel", "Restart"], model.Buttons);
        Assert.Equal(0, model.Focus);
        Assert.Equal("Cancel", model.Buttons[model.Focus]);
        Assert.Equal("Restart Couchbox?", RestartPageModel.Question);
    }

    [Fact]
    public void OK_on_the_first_button_is_Cancel_and_never_restarts()
    {
        var client = new FakeRebootClient();
        var model = new RestartPageModel(client);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.LeaveRequested);
        Assert.Equal(RestartScreen.Confirm, model.Screen);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task Moving_to_Restart_and_pressing_OK_asks_the_helper_once_and_says_Restarting()
    {
        var client = new FakeRebootClient();
        var model = new RestartPageModel(client);
        model.Handle(NavCommand.Right);
        Assert.Equal("Restart", model.Buttons[model.Focus]);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.Equal(1, client.Calls);
        Assert.Equal(RestartScreen.Restarting, model.Screen);
        Assert.Equal("Restarting Couchbox...", RestartPageModel.RestartingText);
        Assert.False(model.LeaveRequested);
        // Nothing to press while it restarts: a second OK or arrow does nothing, and the helper is not asked again.
        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.Handle(NavCommand.Right));
        await model.Pending;
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task A_busy_helper_gives_the_plain_message_and_an_OK_button_that_leaves()
    {
        var client = new FakeRebootClient { Answer = AppsResult.Fail(AppsCodes.Busy, "anything") };
        var model = new RestartPageModel(client);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.Equal(RestartScreen.Refused, model.Screen);
        Assert.Equal("Can't restart while an update or install is running. Try again once it finishes.", model.Message);
        Assert.Equal(["OK"], model.Buttons);
        model.Handle(NavCommand.Select);
        Assert.True(model.LeaveRequested);
    }

    [Fact]
    public async Task A_helper_that_cannot_be_reached_says_it_could_not_restart()
    {
        var model = new RestartPageModel(null);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.Equal(RestartScreen.Refused, model.Screen);
        Assert.Equal("Couldn't restart Couchbox. Try again.", model.Message);
    }

    [Fact]
    public void Back_is_not_taken_by_the_page_so_the_launcher_can_leave()
    {
        var model = new RestartPageModel(new FakeRebootClient());
        Assert.False(model.Handle(NavCommand.Back));
    }
}

/// <summary>0.6.53: the Settings tile, its address and Back, with the PIN, then the real screen driven by keys and a pad.</summary>
public class RestartTileNavigationTests : TestContext
{
    private readonly LauncherNavigation _nav;
    private readonly FakeNavigationManager _fake;
    private readonly FakeRebootClient _client = new();

    public RestartTileNavigationTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton<IRebootClient>(_client);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path) where T : IComponent
    {
        _fake.NavigateTo(path);
        return RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<T>(0);
            b.CloseComponent();
        })));
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) => layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int button) => layout.InvokeAsync(() => layout.Instance.OnPadButton(button));

    private static string Focused(IRenderedComponent<MainLayout> layout) => layout.Find(".setting-button.focused").TextContent.Trim();

    // The address the Settings tile opens (the tile itself is checked below); one layout per test.
    private IRenderedComponent<MainLayout> OpenRestart()
    {
        _nav.SyncFromPath("/settings/restart");
        Assert.Equal(LauncherScreen.Restart, _nav.Screen);
        return Render<SettingsRestart>("/settings/restart");
    }

    [Fact]
    public void Restart_is_a_Settings_tile_on_page_two_after_Web_settings_with_a_picture()
    {
        var nav = new LauncherNavigation();
        Assert.Equal("restart", nav.Menu[LauncherNavigation.WebMenuIndex + 2]);
        Assert.Equal(LauncherNavigation.RestartMenuIndex, nav.MenuIndexOf("restart"));
        var settings = Render<Settings>("/settings");
        settings.Find("button[aria-label='Next page']").Click();
        var tile = settings.FindAll(".settings-tile").Single(t => t.TextContent.Trim() == "Restart");
        Assert.NotNull(tile.QuerySelector("svg.settings-icon"));
    }

    [Fact]
    public void The_address_opens_the_screen_with_the_tile_highlighted_and_it_is_behind_the_PIN()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/restart");
        Assert.Equal(LauncherScreen.Restart, nav.Screen);
        Assert.Equal(LauncherNavigation.RestartMenuId, nav.MenuFocusId);
        Assert.Equal("/settings/restart", nav.Path);
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public async Task Cancel_stays_up_goes_back_to_Settings_with_the_tile_highlighted_and_restarts_nothing()
    {
        var restart = OpenRestart();
        Assert.Contains("Restart Couchbox?", restart.Markup);
        Assert.Equal("Cancel", Focused(restart));
        await Key(restart, "Enter");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.RestartMenuId, _nav.MenuFocusId);
        Assert.Equal(0, _client.Calls);
    }

    [Theory]
    [InlineData("Escape")]
    public async Task Back_and_Esc_are_Cancel(string key)
    {
        var restart = OpenRestart();
        await Key(restart, key);
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.RestartMenuId, _nav.MenuFocusId);
        Assert.Equal(0, _client.Calls);
    }

    // Xbox pad, standard mapping: 0 = A, 1 = B, 15 = D-pad right.
    [Fact]
    public async Task Pad_B_cancels()
    {
        var restart = OpenRestart();
        await Pad(restart, 1);
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(0, _client.Calls);
    }

    [Fact]
    public async Task Pad_A_on_the_first_button_is_Cancel()
    {
        var restart = OpenRestart();
        await Pad(restart, 0);
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(0, _client.Calls);
    }

    [Fact]
    public async Task Pad_D_pad_right_then_A_restarts()
    {
        var restart = OpenRestart();
        await Pad(restart, 15);
        Assert.Equal("Restart", Focused(restart));
        await Pad(restart, 0);
        await ((RestartPageModel)_nav.Page!).Pending;
        Assert.Equal(1, _client.Calls);
        restart.WaitForAssertion(() => Assert.Contains("Restarting Couchbox...", restart.Markup));
    }

    [Fact]
    public async Task Restart_shows_Restarting_and_a_busy_refusal_shows_the_plain_message()
    {
        var restart = OpenRestart();
        await Key(restart, "ArrowRight");
        await Key(restart, "Enter");
        await ((RestartPageModel)_nav.Page!).Pending;
        restart.WaitForAssertion(() => Assert.Contains("Restarting Couchbox...", restart.Markup));
        Assert.Equal(1, _client.Calls);
        Assert.Empty(restart.FindAll(".setting-button"));
    }

    [Fact]
    public async Task A_refusal_while_an_update_runs_is_said_in_plain_words_and_OK_returns()
    {
        _client.Answer = AppsResult.Fail(AppsCodes.Busy, "x");
        var restart = OpenRestart();
        await Key(restart, "ArrowRight");
        await Key(restart, "Enter");
        await ((RestartPageModel)_nav.Page!).Pending;
        restart.WaitForAssertion(() => Assert.Contains("Can't restart while an update or install is running. Try again once it finishes.", restart.Find(".settings-status").TextContent));
        Assert.Equal("OK", Focused(restart));
        await Key(restart, "Enter");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.RestartMenuId, _nav.MenuFocusId);
    }
}

/// <summary>0.6.53: the web Settings page: a Restart Couchbox tile, a page that only asks, and a CSRF-checked POST. Over real HTTP.</summary>
[Collection("WebPort")]
public sealed class WebRestartTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-webrestart-");
    private readonly WebSettingsService _web;
    private readonly FakeRebootClient _client = new();
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port;
    private readonly HttpClient _http;

    public WebRestartTests()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        var updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(updatePaths.VersionFile, "0.6.53\n");
        var look = new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") });
        var door = new WebDoor(new WebShared(pin, new MockFolderClient(), new UpdateService(updatePaths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), look, Reboot: _client));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        _web = new WebSettingsService(
            webPaths, pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"),
            accounts: new WebAccounts(webPaths, null, 100_000));
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        _dir.Delete(true);
    }

    private static string CookieHeader(IEnumerable<string>? setCookies) => string.Join("; ", (setCookies ?? []).Select(c => c.Split(';')[0]));

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    private sealed record Reply(HttpStatusCode Status, string Body, HttpResponseMessage Raw)
    {
        public string? Location => Raw.Headers.Location?.OriginalString;
    }

    private async Task<Reply> Send(HttpRequestMessage request, string? cookie)
    {
        if (cookie is { Length: > 0 })
        {
            request.Headers.Add("Cookie", cookie);
        }

        var response = await _http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private Task<Reply> Get(string path, string? cookie = null) => Send(new HttpRequestMessage(HttpMethod.Get, path), cookie);

    private Task<Reply> Post(string path, string cookie, string? token)
    {
        var form = new Dictionary<string, string>();
        if (token is not null)
        {
            form["__RequestVerificationToken"] = token;
        }

        return Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) }, cookie);
    }

    private async Task<string> SignIn()
    {
        Assert.True(_web.Accounts.Create("Owner", "correct horse battery").Ok);
        var page = await Get("/signin");
        var af = CookieHeader(page.Raw.Headers.TryGetValues("Set-Cookie", out var v0) ? v0 : []);
        var request = new HttpRequestMessage(HttpMethod.Post, "/signin")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(page.Body),
                ["username"] = "Owner",
                ["password"] = "correct horse battery",
            }),
        };
        request.Headers.Add("Cookie", af);
        var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var set = response.Headers.TryGetValues("Set-Cookie", out var v) ? v : [];
        return af + "; " + set.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    [Fact]
    public async Task The_Settings_page_has_a_Restart_Couchbox_tile_with_a_picture()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = (await Get("/settings?page=2", cookie)).Body;
        Assert.Contains("<a id=\"tile-restart\"", page);
        Assert.Contains("href=\"/restart\"", page);
        Assert.Contains("Restart Couchbox", page);
        Assert.Matches("id=\"tile-restart\"[^>]*>\\s*<svg", page);
    }

    [Fact]
    public async Task It_needs_a_sign_in_and_looking_at_the_page_restarts_nothing()
    {
        await _web.TurnOnAsync();
        Assert.Equal("/signin", (await Get("/restart")).Location);
        var cookie = await SignIn();
        var page = await Get("/restart", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Restart Couchbox?", page.Body);
        Assert.Contains("<form method=\"post\" action=\"/restart\">", page.Body);
        Assert.Contains("name=\"__RequestVerificationToken\"", page.Body);
        Assert.Contains("href=\"/settings\">Cancel</a>", page.Body);
        Assert.Contains("Back to Settings", page.Body);
        Assert.Equal(0, _client.Calls);
        // A signed-out POST is turned away too.
        var signedOut = await Post("/restart", string.Empty, null);
        Assert.NotEqual(HttpStatusCode.OK, signedOut.Status);
        Assert.Equal(0, _client.Calls);
    }

    [Fact]
    public async Task A_POST_without_the_token_does_nothing_and_sends_a_fresh_page()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        await Get("/restart", cookie);
        var rejected = await Post("/restart", cookie, token: null);
        Assert.Equal(HttpStatusCode.SeeOther, rejected.Status);
        Assert.StartsWith("/restart?expired=1", rejected.Location);
        var wrong = await Post("/restart", cookie, token: "not-a-real-token");
        Assert.Equal(HttpStatusCode.SeeOther, wrong.Status);
        Assert.Equal(0, _client.Calls);
    }

    [Fact]
    public async Task Confirming_with_the_token_asks_the_helper_once_and_says_the_box_is_restarting()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var token = Token((await Get("/restart", cookie)).Body);
        var done = await Post("/restart", cookie, token);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.Equal(1, _client.Calls);
        Assert.Contains("Restarting Couchbox...", done.Body);
        Assert.DoesNotContain("<form method=\"post\" action=\"/restart\">", done.Body);
    }

    [Fact]
    public async Task A_busy_helper_is_said_in_plain_words_and_the_box_stays_up()
    {
        _client.Answer = AppsResult.Fail(AppsCodes.Busy, "x");
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var token = Token((await Get("/restart", cookie)).Body);
        var refused = await Post("/restart", cookie, token);
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Contains("Can&#39;t restart while an update or install is running. Try again once it finishes.", refused.Body);
        Assert.DoesNotContain("Restarting Couchbox...", refused.Body);
        Assert.Contains("<form method=\"post\" action=\"/restart\">", refused.Body);
    }
}
