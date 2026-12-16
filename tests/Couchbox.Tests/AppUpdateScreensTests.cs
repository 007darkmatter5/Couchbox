using System.Net;
using System.Net.Sockets;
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

/// <summary>What the update screens and Update now do about installed apps (the Games app after an OS update).</summary>
internal static class AppUpdateKit
{
    public sealed class Checker(UpdateOffer? offer) : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult(offer);
    }

    public static UpdateOffer Offer(string version = "0.7.0")
    {
        SemVer.TryParse(version, out var v);
        return new UpdateOffer(v, "p", "https://x.test/p", "https://x.test/s");
    }

    public static UpdatePaths UpdatePaths(string dir)
    {
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(dir, "version"),
            OsRelease = Path.Combine(dir, "os-release"),
            StateDir = Path.Combine(dir, "state"),
            StatusDir = Path.Combine(dir, "status"),
            RunDir = Path.Combine(dir, "run"),
        };
        File.WriteAllText(paths.VersionFile, "0.6.39\n");
        return paths;
    }

    public static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    public static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    public static void Install(AppsPaths paths, List<InstalledCore> cores) =>
        InstalledStore.Write(paths, [new InstalledApp("games", "1", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow)]);

    public static UpdateService Service(UpdatePaths paths, AppsPaths apps, IAppsClient client, UpdateOffer? offer, TimeSpan? limit = null) => new(
        paths, new Checker(offer), log: _ => { }, apps: client,
        appReport: () => AppUpdates.Report(new FixedCatalogSource(TestCatalog.BuildWithArcade()), apps, "x86_64"),
        appsPoll: TimeSpan.FromMilliseconds(1), appsLimit: limit);
}

public class UpdateNowWithAppsTests : AppsTestBase
{
    private readonly UpdatePaths _update;
    private readonly ScriptedApps _client;

    public UpdateNowWithAppsTests()
    {
        _update = AppUpdateKit.UpdatePaths(Tmp.FullName);
        _client = new ScriptedApps(Paths) { OnDone = () => AppUpdateKit.Install(Paths, AppUpdateKit.AllCores()) };
        AppUpdateKit.Install(Paths, AppUpdateKit.OldCores());
    }

    private UpdateService Service(UpdateOffer? offer = null, TimeSpan? limit = null) => AppUpdateKit.Service(_update, Paths, _client, offer, limit);

    [Fact]
    public async Task Check_lists_the_app_update_beside_an_up_to_date_couchbox()
    {
        var service = Service();
        Assert.Equal(["Games: new arcade emulator"], service.AppLines);
        await service.CheckAsync();
        Assert.Equal("Couchbox is up to date.", service.Message);
        Assert.Equal(["Games: new arcade emulator"], service.AppLines);
    }

    [Fact]
    public async Task Check_lists_the_app_update_beside_a_ready_couchbox_version()
    {
        var service = Service(AppUpdateKit.Offer());
        await service.CheckAsync();
        Assert.Equal("Couchbox 0.7.0 is ready", service.Message);
        Assert.Equal(["Games: new arcade emulator"], service.AppLines);
    }

    [Fact]
    public async Task Everything_current_says_so_in_plain_words_and_lists_nothing()
    {
        AppUpdateKit.Install(Paths, AppUpdateKit.AllCores());
        var service = Service();
        await service.CheckAsync();
        Assert.Equal("Couchbox and your apps are up to date.", service.Message);
        Assert.Empty(service.AppLines);
    }

    [Fact]
    public async Task With_no_app_installed_the_old_wording_stays()
    {
        InstalledStore.Write(Paths, []);
        var service = Service();
        await service.CheckAsync();
        Assert.Equal("Up to date", service.Message);
    }

    [Fact]
    public async Task Without_an_apps_helper_the_service_behaves_as_before()
    {
        var service = new UpdateService(_update, new AppUpdateKit.Checker(null), log: _ => { });
        await service.CheckAsync();
        Assert.Equal("Up to date", service.Message);
        Assert.Empty(service.AppLines);
        await service.UpdateNowAsync();
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
    }

    [Fact]
    public async Task Update_now_with_an_unknown_couchbox_update_installs_the_apps_first_and_then_asks_the_root_updater()
    {
        var service = Service();
        var seen = new List<string>();
        _client.OnDone = () =>
        {
            // The job is ending: the box must not have been asked to restart yet.
            seen.Add(File.Exists(_update.RequestFile) ? "request" : "no request");
            seen.Add(service.Message);
            AppUpdateKit.Install(Paths, AppUpdateKit.AllCores());
        };
        await service.UpdateNowAsync();
        Assert.True(service.Busy);
        Assert.Equal("Updating Games… 0%", service.Message);
        await service.Work;
        Assert.Equal(["no request", "Updating Games… 40%"], seen);
        Assert.Equal(["games"], _client.Installs);
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
        Assert.Equal("Checking…", service.Message);
    }

    [Fact]
    public async Task Update_now_with_a_ready_couchbox_version_does_the_same()
    {
        var service = Service(AppUpdateKit.Offer());
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["games"], _client.Installs);
        Assert.True(File.Exists(_update.RequestFile));
    }

    [Fact]
    public async Task Update_now_when_only_apps_are_pending_updates_only_the_apps_and_never_asks_for_a_restart()
    {
        var service = Service();
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Equal(["games"], _client.Installs);
        Assert.False(File.Exists(_update.RequestFile));
        Assert.False(service.Busy);
        Assert.Equal("Couchbox and your apps are up to date.", service.Message);
    }

    [Fact]
    public async Task Update_now_with_no_pending_app_is_the_old_request_straight_away()
    {
        AppUpdateKit.Install(Paths, AppUpdateKit.AllCores());
        var service = Service();
        await service.UpdateNowAsync();
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
        Assert.Empty(_client.Installs);
        Assert.Equal("Checking…", service.Message);

        // Even right after a check said up to date: asking the root updater to look still works.
        File.Delete(_update.RequestFile);
        var again = Service();
        await again.CheckAsync();
        await again.UpdateNowAsync();
        Assert.True(File.Exists(_update.RequestFile));
    }

    [Fact]
    public async Task A_failed_app_update_does_not_hold_back_the_couchbox_update()
    {
        _client.JobFails = true;
        var service = Service();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.True(File.Exists(_update.RequestFile));
    }

    [Fact]
    public async Task A_failed_app_only_update_says_so_in_plain_words_and_asks_for_no_restart()
    {
        _client.JobFails = true;
        var service = Service();
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.False(File.Exists(_update.RequestFile));
        Assert.Equal("Couldn't update right now. Try again later.", service.Message);
        Assert.False(service.Busy);
    }

    [Fact]
    public async Task A_job_the_store_already_runs_that_never_ends_fails_the_apps_part_without_hanging()
    {
        _client.ExternalJob = true;
        var service = Service(limit: TimeSpan.FromMilliseconds(30));
        await service.CheckAsync();
        await service.UpdateNowAsync();
        await service.Work;
        Assert.Empty(_client.Installs);
        Assert.Equal("Couldn't update right now. Try again later.", service.Message);
    }

    [Fact]
    public async Task Update_now_while_busy_does_nothing_more()
    {
        _client.RunningPolls = 50;
        var service = Service();
        await service.UpdateNowAsync();
        var first = service.Work;
        await service.UpdateNowAsync();
        Assert.Same(first, service.Work);
        await first;
        Assert.Single(_client.Installs);
    }

    [Fact]
    public async Task A_pi_has_no_app_lines_and_the_old_update_now()
    {
        var service = new UpdateService(_update, new AppUpdateKit.Checker(null), log: _ => { }, apps: _client,
            appReport: () => AppUpdates.Report(new FixedCatalogSource(TestCatalog.BuildWithArcade()), Paths, "aarch64"),
            appsPoll: TimeSpan.FromMilliseconds(1));
        Assert.Empty(service.AppLines);
        await service.UpdateNowAsync();
        Assert.Empty(_client.Installs);
        Assert.True(File.Exists(_update.RequestFile));
    }
}

/// <summary>Settings > Updates on the TV.</summary>
public class AppUpdateTvScreenTests : TestContext
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-appupd-tv-");
    private readonly AppsPaths _apps;
    private readonly UpdatePaths _update;
    private readonly ScriptedApps _client;

    public AppUpdateTvScreenTests()
    {
        _apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps"), RunDir = Path.Combine(_dir.FullName, "apprun") };
        Directory.CreateDirectory(_apps.AppsDir);
        _update = AppUpdateKit.UpdatePaths(_dir.FullName);
        _client = new ScriptedApps(_apps) { OnDone = () => AppUpdateKit.Install(_apps, AppUpdateKit.AllCores()) };
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private IRenderedComponent<MainLayout> Render(List<InstalledCore>? cores, UpdateOffer? offer = null)
    {
        if (cores is not null)
        {
            AppUpdateKit.Install(_apps, cores);
        }

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(AppUpdateKit.Service(_update, _apps, _client, offer));
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Right);
        tiles.Apply(NavCommand.Select);
        tiles.Apply(NavCommand.Select);
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/updates");
        return RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<SettingsUpdates>(0);
            b.CloseComponent();
        })));
    }

    private static string[] Lines(IRenderedComponent<MainLayout> layout) => layout.FindAll(".update-apps li").Select(l => l.TextContent.Trim()).ToArray();

    [Fact]
    public async Task Check_shows_the_couchbox_result_and_the_app_line()
    {
        var layout = Render(AppUpdateKit.OldCores());
        // The pending app is known before any check.
        Assert.Equal(["Games: new arcade emulator"], Lines(layout));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Equal("Couchbox is up to date.", layout.Find(".settings-status").TextContent.Trim()));
        Assert.Equal(["Games: new arcade emulator"], Lines(layout));
    }

    [Fact]
    public async Task A_ready_couchbox_version_and_an_app_update_show_together()
    {
        var layout = Render(AppUpdateKit.OldCores(), AppUpdateKit.Offer());
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Equal("Couchbox 0.7.0 is ready", layout.Find(".settings-status").TextContent.Trim()));
        Assert.Equal(["Games: new arcade emulator"], Lines(layout));
    }

    [Fact]
    public async Task Nothing_pending_says_couchbox_and_your_apps_are_up_to_date_and_lists_no_apps()
    {
        var layout = Render(AppUpdateKit.AllCores());
        Assert.Empty(layout.FindAll(".update-apps"));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Equal("Couchbox and your apps are up to date.", layout.Find(".settings-status").TextContent.Trim()));
        Assert.Empty(layout.FindAll(".update-apps"));
    }

    [Fact]
    public async Task Update_now_with_only_an_app_pending_updates_the_app_without_a_restart_request()
    {
        var layout = Render(AppUpdateKit.OldCores());
        var service = Services.GetRequiredService<UpdateService>();
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Equal("Couchbox is up to date.", layout.Find(".settings-status").TextContent.Trim()));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        await service.Work;
        layout.WaitForAssertion(() => Assert.Equal("Couchbox and your apps are up to date.", layout.Find(".settings-status").TextContent.Trim()));
        Assert.Empty(layout.FindAll(".update-apps"));
        Assert.Equal(["games"], _client.Installs);
        Assert.False(File.Exists(_update.RequestFile));
    }

    [Fact]
    public async Task While_the_app_updates_the_bar_says_so_in_plain_words()
    {
        _client.RunningPolls = 1000;
        var layout = Render(AppUpdateKit.OldCores());
        var service = Services.GetRequiredService<UpdateService>();
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.StartsWith("Updating Games…", layout.Find(".update-progress-label").TextContent.Trim()));
        Assert.Empty(layout.FindAll(".update-apps"));
        _client.RunningPolls = 0;
        await service.Work;
    }
}

/// <summary>The web Updates page, over real HTTP behind sign-in.</summary>
[Collection("WebPort")]
public sealed class AppUpdateWebTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-appupd-web-");
    private readonly WebSettingsService _web;
    private readonly AppsPaths _apps;
    private readonly UpdatePaths _update;
    private readonly ScriptedApps _client;
    private readonly UpdateService _service;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;

    public AppUpdateWebTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        _update = AppUpdateKit.UpdatePaths(_dir.FullName);
        _apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        Directory.CreateDirectory(_apps.AppsDir);
        _client = new ScriptedApps(_apps) { OnDone = () => AppUpdateKit.Install(_apps, AppUpdateKit.AllCores()) };
        AppUpdateKit.Install(_apps, AppUpdateKit.OldCores());
        _service = AppUpdateKit.Service(_update, _apps, _client, null);
        var games = new GamesPaths { ConfigDir = Path.Combine(_dir.FullName, "config") };
        var client = new MockFolderClient(new FolderItem("games", "games", FolderTypes.Smb, FolderAccess.ReadWrite, "ROMs", FolderState.Online, null, true));
        var roms = new RomsFolderService(client, new FolderPaths { SharesDir = Path.Combine(_dir.FullName, "shares") }, new RomsFolderStore(games), _apps);
        var door = new WebDoor(new WebShared(pin, client, _service, new FolderChangeNotifier(), new RemoteMode(new RemotePaths()),
            new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") }), roms,
            new ControlsStore(new ControlsPaths { Directory = Path.Combine(_dir.FullName, "controls") }), null,
            WebKit.Parts(roms, games)));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        _web = new WebSettingsService(webPaths, pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"),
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

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task<(HttpStatusCode Status, string Body, string? Location)> Send(HttpRequestMessage request, string? cookie)
    {
        if (cookie is { Length: > 0 })
        {
            request.Headers.Add("Cookie", cookie);
        }

        var response = await _http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    private async Task<string> SignIn()
    {
        Assert.True(_web.Accounts.Create("Owner", "correct horse battery").Ok);
        var first = await _http.GetAsync("/signin");
        var af = string.Join("; ", (first.Headers.TryGetValues("Set-Cookie", out var v) ? v : []).Select(c => c.Split(';')[0]));
        var form = await first.Content.ReadAsStringAsync();
        var reply = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/signin")
        {
            Headers = { { "Cookie", af } },
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(form),
                ["username"] = "Owner",
                ["password"] = "correct horse battery",
            }),
        });
        Assert.Equal(HttpStatusCode.Redirect, reply.StatusCode);
        return af + "; " + reply.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    private async Task Post(string path, string cookie, string token) =>
        Assert.Equal(HttpStatusCode.Redirect, (await Send(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
        }, cookie)).Status);

    [Fact]
    public async Task The_page_needs_a_sign_in_and_lists_the_app_update_with_its_reason_beside_the_couchbox_result()
    {
        await _web.TurnOnAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), null)).Status);
        var cookie = await SignIn();
        var page = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), cookie);
        Assert.Contains("<li>Games: new arcade emulator</li>", page.Body);

        await _service.CheckAsync();
        page = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), cookie);
        Assert.Contains("Couchbox is up to date.", page.Body);
        Assert.Contains("<li>Games: new arcade emulator</li>", page.Body);
    }

    [Fact]
    public async Task Everything_current_says_so_and_has_no_app_list()
    {
        AppUpdateKit.Install(_apps, AppUpdateKit.AllCores());
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        await _service.CheckAsync();
        var page = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), cookie);
        Assert.Contains("Couchbox and your apps are up to date.", page.Body);
        Assert.DoesNotContain("app-updates", page.Body);
    }

    [Fact]
    public async Task The_confirm_page_names_the_apps_and_the_post_with_a_known_couchbox_update_or_none_known_does_apps_then_the_request()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var confirm = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates/update"), cookie);
        Assert.Contains("<li>Games: new arcade emulator</li>", confirm.Body);
        Assert.Contains("This restarts the box", confirm.Body);
        Assert.False(File.Exists(_update.RequestFile));

        await Post("/updates/update", cookie, Token(confirm.Body));
        await _service.Work;
        Assert.Equal(["games"], _client.Installs);
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
    }

    [Fact]
    public async Task With_only_an_app_pending_the_confirm_page_says_nothing_restarts_and_no_request_is_made()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        await _service.CheckAsync();
        var confirm = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates/update"), cookie);
        Assert.Contains("does not restart", confirm.Body);
        Assert.DoesNotContain("This restarts the box", confirm.Body);

        await Post("/updates/update", cookie, Token(confirm.Body));
        await _service.Work;
        Assert.Equal(["games"], _client.Installs);
        Assert.False(File.Exists(_update.RequestFile));
        var page = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), cookie);
        Assert.Contains("Couchbox and your apps are up to date.", page.Body);
    }

    [Fact]
    public async Task With_no_app_pending_update_now_is_exactly_what_it_was()
    {
        AppUpdateKit.Install(_apps, AppUpdateKit.AllCores());
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var confirm = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates/update"), cookie);
        Assert.DoesNotContain("app-updates", confirm.Body);
        await Post("/updates/update", cookie, Token(confirm.Body));
        Assert.Equal("now\n", File.ReadAllText(_update.RequestFile));
        Assert.Empty(_client.Installs);
    }

    [Fact]
    public async Task The_check_post_runs_the_check_and_comes_back_to_the_page()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Send(new HttpRequestMessage(HttpMethod.Get, "/updates"), cookie);
        await Post("/updates/check", cookie, Token(page.Body));
        for (var i = 0; i < 100 && _service.Status.State != UpdateState.UpToDate; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(UpdateState.UpToDate, _service.Status.State);
    }
}
