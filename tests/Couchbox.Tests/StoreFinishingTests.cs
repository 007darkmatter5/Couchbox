using Couchbox.Launcher;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.60: a Store install that needs the launcher to restart holds the person on "Finishing up" until the launcher is back, so Home has the new tile.</summary>
public class StoreFinishingTests : AppsTestBase
{
    private readonly PinStore _pins;
    private readonly MockAppsClient _client = new();

    public StoreFinishingTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        Assert.True(_pins.Create("1234"));
    }

    private AppPageViewModel Page(TimeProvider? time = null) =>
        new(TestCatalog.Build().Find("games")!, _client, _pins, Paths, "x86_64", time);

    private void MarkInstalled() =>
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", TestCatalog.InstalledCores(), DateTimeOffset.UtcNow)]);

    [Fact]
    public async Task While_finishing_the_page_shows_finishing_up_with_no_buttons_and_no_ready()
    {
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Finishing, 100);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Progress, vm.View);
        Assert.True(vm.Finishing);
        Assert.Equal("Finishing up", vm.Phase);
        Assert.Empty(vm.Buttons);
        Assert.Contains("Please wait", vm.FinishingLine);
    }

    [Fact]
    public async Task Back_does_nothing_while_finishing_and_goes_back_to_leaving_once_it_is_over()
    {
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Finishing, 100);
        await vm.RefreshAsync();
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.True(vm.Finishing);

        MarkInstalled();
        _client.Finish(true);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Done, vm.View);
        Assert.False(vm.Finishing);
        Assert.Equal(["Open"], vm.Buttons.Select(b => b.Label));
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Back_still_leaves_a_download_in_progress_which_carries_on()
    {
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Downloading, 40);
        await vm.RefreshAsync();
        Assert.False(vm.Finishing);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Removing_never_shows_finishing_up()
    {
        MarkInstalled();
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Remove, "games", AppsPhases.Removing, 50);
        await vm.RefreshAsync();
        Assert.False(vm.Finishing);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task A_page_that_opens_right_after_the_restart_says_ready_not_the_plain_details()
    {
        // The restart reloaded the page: the new one opens on an install that has just finished.
        MarkInstalled();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Finishing, 100);
        _client.Finish(true);
        var vm = Page();
        await vm.RefreshAsync();
        Assert.Equal(AppView.Done, vm.View);
        Assert.Equal("Games is ready.", vm.Title);
        Assert.Equal(["Open"], vm.Buttons.Select(b => b.Label));
    }

    [Fact]
    public async Task An_old_finished_install_is_not_shown_as_ready_again()
    {
        MarkInstalled();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Finishing, 100);
        _client.Finish(true);
        var vm = Page(new LaterTime());
        await vm.RefreshAsync();
        Assert.Equal(AppView.Details, vm.View);
    }

    [Fact]
    public async Task The_page_that_was_showing_ready_when_the_job_ended_still_ends_on_ready()
    {
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Downloading, 80);
        await vm.RefreshAsync();
        MarkInstalled();
        _client.Finish(true);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Done, vm.View);
    }

    [Fact]
    public async Task Home_and_the_settings_key_do_nothing_while_finishing_and_work_again_after()
    {
        var vm = Page();
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Finishing, 100);
        await vm.RefreshAsync();

        var nav = new LauncherNavigation();
        nav.SyncFromPath("/store/games");
        nav.Page = vm;
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);

        MarkInstalled();
        _client.Finish(true);
        await vm.RefreshAsync();
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void The_browser_reconnects_every_quarter_of_a_second_not_every_five_seconds()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "global.json")))
        {
            root = Path.GetDirectoryName(root);
        }

        var web = Path.Combine(root!, "src", "Couchbox.Launcher");
        var app = File.ReadAllText(Path.Combine(web, "Components", "App.razor"));
        var start = File.ReadAllText(Path.Combine(web, "wwwroot", "js", "start.js"));
        Assert.Contains("autostart=\"false\"", app, StringComparison.Ordinal);
        Assert.Contains("js/start.js", app, StringComparison.Ordinal);
        Assert.Contains("retryIntervalMilliseconds", start, StringComparison.Ordinal);
        Assert.Contains("250", start, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", start, StringComparison.Ordinal);
    }

    [Fact]
    public void The_launcher_stops_in_seconds_not_the_hosts_default_thirty()
    {
        var services = LauncherShutdown.Configure(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var options = (Microsoft.Extensions.Options.IOptions<Microsoft.Extensions.Hosting.HostOptions>)provider.GetService(typeof(Microsoft.Extensions.Options.IOptions<Microsoft.Extensions.Hosting.HostOptions>))!;
        Assert.Equal(TimeSpan.FromSeconds(3), options.Value.ShutdownTimeout);
        Assert.True(options.Value.ShutdownTimeout < TimeSpan.FromSeconds(30));

        // And the real launcher host really uses it.
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "global.json")))
        {
            root = Path.GetDirectoryName(root);
        }

        var program = File.ReadAllText(Path.Combine(root!, "src", "Couchbox.Launcher", "Program.cs"));
        Assert.Contains("LauncherShutdown.Configure(builder.Services)", program, StringComparison.Ordinal);
    }
}
