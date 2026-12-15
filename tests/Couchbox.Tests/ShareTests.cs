using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Share;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class ShareServiceTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-share-");

    public void Dispose() => _tmp.Delete(true);

    private string ShareDir => Path.Combine(_tmp.FullName, "share");

    private ShareChoiceService Service() => new(new ShareChoicePaths { Directory = ShareDir });

    private JsonElement File_() => JsonDocument.Parse(File.ReadAllText(Path.Combine(ShareDir, "choice.json"))).RootElement;

    [Fact]
    public void Missing_file_is_not_asked_and_off()
    {
        var s = Service();
        Assert.Null(s.Read());
        Assert.False(s.Sharing);
        Assert.True(s.ShouldAskAtBoot());
    }

    [Fact]
    public void Corrupt_file_is_not_asked_and_does_not_throw()
    {
        Directory.CreateDirectory(ShareDir);
        File.WriteAllText(Path.Combine(ShareDir, "choice.json"), "{ not json");
        var s = Service();
        Assert.Null(s.Read());
        Assert.True(s.ShouldAskAtBoot());
    }

    [Fact]
    public void Decline_stores_off_without_an_id()
    {
        var s = Service();
        s.Decline();
        Assert.False(s.Sharing);
        Assert.False(s.ShouldAskAtBoot());
        Assert.False(File_().GetProperty("sharing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, File_().GetProperty("installId").ValueKind);
    }

    [Fact]
    public void Accept_creates_a_32_hex_id()
    {
        var s = Service();
        var choice = s.Accept();
        Assert.True(s.Sharing);
        Assert.Matches("^[0-9a-f]{32}$", choice.InstallId);
        Assert.Equal(choice.InstallId, File_().GetProperty("installId").GetString());
    }

    [Fact]
    public async Task Accept_stop_accept_keeps_the_same_id_and_updates_the_time()
    {
        var s = Service();
        var first = s.Accept();
        await Task.Delay(5);
        var stopped = s.Decline();
        Assert.False(s.Sharing);
        Assert.Equal(first.InstallId, File_().GetProperty("installId").GetString());
        Assert.NotEqual(first.ChangedAt, stopped.ChangedAt);
        await Task.Delay(5);
        var again = s.Accept();
        Assert.Equal(first.InstallId, again.InstallId);
        Assert.NotEqual(stopped.ChangedAt, again.ChangedAt);
    }

    [Fact]
    public void Decline_then_accept_creates_the_id_then()
    {
        var s = Service();
        Assert.Null(s.Decline().InstallId);
        Assert.Matches("^[0-9a-f]{32}$", s.Accept().InstallId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stored_choice_is_not_asked_again_by_a_fresh_service(bool sharing)
    {
        var first = Service();
        if (sharing)
        {
            first.Accept();
        }
        else
        {
            first.Decline();
        }

        var fresh = Service();
        Assert.False(fresh.ShouldAskAtBoot());
        Assert.Equal(sharing, fresh.Sharing);
    }

    [Fact]
    public void Directory_is_0700_and_file_0600()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Service().Accept();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(ShareDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(ShareDir, "choice.json")));
        Assert.Single(Directory.GetFileSystemEntries(ShareDir));
    }

    [Fact]
    public void An_unwritable_directory_does_not_crash_or_ask_again()
    {
        var blocker = Path.Combine(_tmp.FullName, "blocker");
        File.WriteAllText(blocker, "x");
        var s = new ShareChoiceService(new ShareChoicePaths { Directory = Path.Combine(blocker, "share") });

        s.Decline();

        Assert.False(s.ShouldAskAtBoot());
        Assert.False(s.Sharing);
        s.Accept();
        Assert.True(s.Sharing);
    }

    [Theory]
    [InlineData("GET", "/", "text/html,application/xhtml+xml", true)]
    [InlineData("GET", "/health", "text/html", false)]
    [InlineData("GET", "/_blazor", "text/html", false)]
    [InlineData("POST", "/", "text/html", false)]
    [InlineData("GET", "/", "application/json", false)]
    public void Boot_ask_only_redirects_a_page_load_of_the_root(string method, string path, string accept, bool expected)
    {
        var s = Service();
        Assert.Equal(expected, s.BeginBootAskIfNeeded(method, path, accept));
        Assert.Equal(expected, s.BootAskActive);
    }

    [Fact]
    public void Boot_ask_does_not_redirect_once_a_choice_is_stored()
    {
        var s = Service();
        s.Decline();
        Assert.False(s.BeginBootAskIfNeeded("GET", "/", "text/html"));
        Assert.False(s.BootAskActive);
    }

    [Fact]
    public void Model_buttons_and_focus_follow_the_state()
    {
        var s = Service();
        var m = new ShareChoiceModel(s);
        Assert.Equal(new[] { "no", "share" }, m.Buttons);
        Assert.Equal("no", m.FocusId);
        m.Handle(NavCommand.Down);
        Assert.Equal("share", m.FocusId);
        m.Handle(NavCommand.Up);
        Assert.Equal("no", m.FocusId);

        m.Handle(NavCommand.Down);
        m.Handle(NavCommand.Select);
        Assert.Equal(new[] { "stop" }, m.Buttons);
        Assert.Equal(ShareChoiceModel.On, m.Status);
        Assert.False(m.LeaveRequested);
        m.Handle(NavCommand.Down);
        Assert.Equal("stop", m.FocusId);

        m.Handle(NavCommand.Select);
        Assert.Equal(new[] { "share" }, m.Buttons);
        Assert.Equal(ShareChoiceModel.Off, m.Status);
        Assert.False(m.LeaveRequested);
    }

    [Fact]
    public void Model_no_thanks_stores_off_and_leaves()
    {
        var s = Service();
        var m = new ShareChoiceModel(s);
        m.Handle(NavCommand.Select);
        Assert.True(m.LeaveRequested);
        Assert.False(s.ShouldAskAtBoot());
        Assert.False(s.Sharing);
    }

    [Fact]
    public void Back_on_a_first_visit_stores_off_and_leaves()
    {
        var s = Service();
        var m = new ShareChoiceModel(s);
        m.Handle(NavCommand.Back);
        Assert.True(m.LeaveRequested);
        Assert.False(s.ShouldAskAtBoot());
        Assert.False(File_().GetProperty("sharing").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Back_with_a_stored_choice_changes_nothing(bool sharing)
    {
        var s = Service();
        if (sharing)
        {
            s.Accept();
        }
        else
        {
            s.Decline();
        }

        var before = File.ReadAllText(Path.Combine(ShareDir, "choice.json"));
        var m = new ShareChoiceModel(s);
        m.Handle(NavCommand.Back);

        Assert.True(m.LeaveRequested);
        Assert.Equal(before, File.ReadAllText(Path.Combine(ShareDir, "choice.json")));
        Assert.Equal(sharing, s.Sharing);
    }

    [Fact]
    public void Leave_goes_home_after_the_boot_ask_and_to_settings_otherwise()
    {
        var s = Service();
        var m = new ShareChoiceModel(s);
        Assert.False(m.Leave());

        s.BootAskActive = true;
        Assert.True(m.Leave());
        Assert.False(s.BootAskActive);
    }

    [Fact]
    public void Choice_model_and_help_page_stay_offline()
    {
        var root = HardwareReportTests_Root();
        var files = new[] { "ShareChoiceService.cs", "ShareChoiceModel.cs", "ShareChoice.cs" }
            .Select(f => Path.Combine(root, "src/Couchbox.Launcher/Share", f))
            .Append(Path.Combine(root, "src/Couchbox.Launcher/Components/Pages/SettingsHelp.razor"));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("HttpClient", text);
            Assert.DoesNotContain("System.Net", text);
            Assert.DoesNotContain("IntakeUrl", text);
        }
    }

    [Fact]
    public void Only_ShareSender_uses_the_network_and_the_intake_url_is_in_one_place()
    {
        var dir = Path.Combine(HardwareReportTests_Root(), "src/Couchbox.Launcher/Share");
        var withNetwork = Directory.GetFiles(dir, "*.cs")
            .Where(f =>
            {
                var t = File.ReadAllText(f);
                return t.Contains("HttpClient") || t.Contains("System.Net.Sockets") || t.Contains("SocketsHttpHandler")
                    || t.Contains("WebRequest") || t.Contains("TcpClient");
            })
            .Select(Path.GetFileName)
            .ToArray();
        Assert.Equal(["ShareSender.cs"], withNetwork);

        var src = Path.Combine(HardwareReportTests_Root(), "src");
        var urlFiles = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(src, "*.razor", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("couchbox-intake.lv426.cloud"))
            .Select(f => Path.GetFileName(f))
            .Order()
            .ToArray();
        // The constant, and the consent sentence that tells the person where it goes.
        Assert.Equal(["ShareChoiceModel.cs", "ShareContext.cs"], urlFiles);
        Assert.Single(Directory.GetFiles(src, "ShareContext.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Split("couchbox-intake.lv426.cloud").Length == 2));
    }

    [Fact]
    public void Tmpfiles_creates_the_share_folder_for_the_launcher_user()
    {
        var tmpfiles = File.ReadAllText(Path.Combine(HardwareReportTests_Root(), "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/share 0700 couch couch -", tmpfiles);
    }

    private static string HardwareReportTests_Root() => CollectorHarness.RepoRoot();
}

public class ShareUiTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-shareui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private string ChoiceFile => Path.Combine(_tmp.FullName, "share", "choice.json");

    private ShareChoiceService _share = null!;
    private LauncherNavigation _nav = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render<T>(string path, Action<ShareChoiceService>? seed = null, bool bootAsk = false)
        where T : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _share = new ShareChoiceService(new ShareChoicePaths { Directory = Path.Combine(_tmp.FullName, "share") });
        seed?.Invoke(_share);
        _share.BootAskActive = bootAsk;
        Services.AddSingleton(_share);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray();

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    private static string[] Tiles(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();

    [Fact]
    public void First_visit_shows_the_status_consent_and_two_buttons()
    {
        var layout = Render<SettingsHelp>("/settings/help");

        Assert.Equal("Settings", layout.Find("h1.settings-title").TextContent.Trim());
        Assert.Equal("Help improve Couchbox", layout.Find("h2").TextContent.Trim());
        Assert.Equal("Sharing is off", layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(new[] { "No thanks", "Share anonymously" }, Buttons(layout));
        Assert.Equal("No thanks", Focused(layout));
    }

    [Fact]
    public async Task Arrows_move_only_with_two_buttons_and_enter_runs_the_actions()
    {
        var layout = Render<SettingsHelp>("/settings/help");
        await Key(layout, "ArrowDown");
        Assert.Equal("Share anonymously", Focused(layout));
        await Key(layout, "ArrowLeft");
        Assert.Equal("No thanks", Focused(layout));
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");

        Assert.Equal("Sharing is on", layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(new[] { "Stop sharing" }, Buttons(layout));
        Assert.Equal("Stop sharing", Focused(layout));
        await Key(layout, "ArrowDown");
        Assert.Equal("Stop sharing", Focused(layout));
        Assert.True(_share.Sharing);

        await Key(layout, "Enter");
        Assert.Equal("Sharing is off", layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(new[] { "Share anonymously" }, Buttons(layout));
        Assert.False(_share.Sharing);
        Assert.EndsWith("/settings/help", _fake.Uri);
    }

    [Fact]
    public async Task Mouse_click_presses_a_button()
    {
        var layout = Render<SettingsHelp>("/settings/help");
        layout.FindAll(".setting-button")[1].Click();
        Assert.True(_share.Sharing);
        Assert.Equal(new[] { "Stop sharing" }, Buttons(layout));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task No_thanks_leaves_to_settings_normally_and_to_the_tiles_after_the_boot_ask()
    {
        var layout = Render<SettingsHelp>("/settings/help");
        await Key(layout, "Enter");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.False(_share.ShouldAskAtBoot());
    }

    [Fact]
    public async Task No_thanks_after_the_boot_ask_goes_to_the_tiles_and_clears_the_flag()
    {
        var layout = Render<SettingsHelp>("/settings/help", bootAsk: true);
        await Key(layout, "Enter");
        Assert.True(new Uri(_fake.Uri).AbsolutePath == "/");
        Assert.False(_share.BootAskActive);
    }

    [Fact]
    public async Task Esc_on_the_first_boot_ask_stores_off_and_goes_to_the_tiles()
    {
        var layout = Render<SettingsHelp>("/settings/help", bootAsk: true);
        await Key(layout, "Escape");
        Assert.Equal("/", new Uri(_fake.Uri).AbsolutePath);
        Assert.False(_share.ShouldAskAtBoot());
        Assert.False(_share.Sharing);
    }

    [Fact]
    public async Task Esc_with_sharing_on_leaves_it_on_and_returns_to_settings()
    {
        var layout = Render<SettingsHelp>("/settings/help", s => s.Accept());
        Assert.Equal("Sharing is on", layout.Find(".settings-status").TextContent.Trim());
        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.True(_share.Sharing);
        Assert.Equal(LauncherNavigation.HelpMenuIndex, _nav.MenuIndex);
    }

    [Fact]
    public void Off_state_shows_only_share_anonymously()
    {
        var layout = Render<SettingsHelp>("/settings/help", s => s.Decline());
        Assert.Equal(new[] { "Share anonymously" }, Buttons(layout));
        Assert.Equal("Share anonymously", Focused(layout));
        Assert.Equal("Sharing is off", layout.Find(".settings-status").TextContent.Trim());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Consent_text_is_always_there_and_never_shows_counts_or_the_id(int state)
    {
        var layout = Render<SettingsHelp>("/settings/help", s =>
        {
            if (state == 1)
            {
                s.Decline();
            }
            else if (state == 2)
            {
                s.Accept();
            }
        });

        var paragraphs = layout.FindAll("p.consent-text").Select(p => p.TextContent.Trim()).ToArray();
        Assert.Equal(
            new[]
            {
                "If you say yes, this box sends anonymous information to help make Couchbox better. Only the person who makes Couchbox can see it.",
                "It goes over the internet to couchbox-intake.lv426.cloud: a short check-in about once a day, and a report if Couchbox or its updater crashes, or an update fails or is undone.",
                "This is not tied to your name. A random ID is used instead. The kind of machine (for example an Intel PC or a Pi 5) can still identify a box.",
                "What is sent: the random ID; the Couchbox version; whether this is a PC or a Pi, and which model; whether video is Intel Quick Sync or software only; the time it was sent; and crash details, with secrets and addresses removed.",
                "Never sent: Wi-Fi names or passwords, IP addresses, Plex server names, ROM or game titles, or the full Status hardware report.",
                "Stop sharing stops sending right away. Crash reports are kept 90 days, and a box's check-ins until it has not been seen for 180 days.",
                "This setting is behind the parental PIN.",
            },
            paragraphs);

        var markup = layout.Markup;
        Assert.DoesNotContain("Nothing is sent yet", markup);
        Assert.DoesNotContain("would later", markup);
        Assert.DoesNotContain("opened", markup);
        Assert.DoesNotContain("how often", markup);
        Assert.DoesNotContain("counts", markup);
        var id = _share.Read()?.InstallId;
        if (id is not null)
        {
            Assert.DoesNotContain(id, markup);
        }
    }

    [Fact]
    public async Task Settings_menu_has_three_entries_and_help_is_reachable_and_returns_highlighted()
    {
        var layout = Render<Settings>("/settings");
        // 0.6.26: the first page of the tile grid holds eight tiles; the rest are on page 2 (0.6.35).
        Assert.Equal(new[] { "Status", "Updates", "Network", "Network folders", "Bluetooth", "Sound output", "Controls", "Background" }, Tiles(layout));

        // Right on the last column of the first row turns the page: Help improve Couchbox is the first tile of page 2.
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        Assert.Equal("Help improve Couchbox", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/help", _fake.Uri);

        // The route changes; the layout in this test keeps its body, so drive Back through the navigation model.
        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.HelpMenuId, _nav.MenuFocusId);

        await Key(layout, "Escape");
        Assert.Equal("/", new Uri(_fake.Uri).AbsolutePath);
    }

    [Fact]
    public void Select_still_opens_updates_and_network()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Status, nav.Screen);

        nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Updates, nav.Screen);

        nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Network, nav.Screen);
        Assert.Equal("/settings/network", nav.Path);

        nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/help");
        Assert.Equal(LauncherNavigation.HelpMenuIndex, nav.MenuIndex);
        Assert.Equal("/settings/help", nav.Path);
    }
}
