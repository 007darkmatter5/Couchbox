using Couchbox.Launcher.Hardware;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Bluetooth;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Install;
using Microsoft.AspNetCore.DataProtection;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Share;
using Couchbox.Launcher.Toast;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using MudBlazor.Services;

// The root half of the updater runs from systemd as this same binary, before
// any web host exists: Couchbox.Launcher --updater now|auto|boot-check|refresh-list
if (args.Length >= 1 && args[0] == "--updater")
{
    return await UpdaterCli.RunAsync(args[1..]);
}

// Run by systemd (ExecStopPost, as root) when the launcher or updater ends: --report-exit launcher|updater.
if (args.Length >= 1 && args[0] == "--report-exit")
{
    return await ReportExitCli.RunAsync(args[1..]);
}

// The root half of Settings > Network, also this binary: --netd serve|apply.
if (args.Length >= 1 && args[0] == "--netd")
{
    return await NetdCli.RunAsync(args[1..]);
}

// The root half of Settings > Network folders, also this binary: --mountd serve|apply.
if (args.Length >= 1 && args[0] == "--mountd")
{
    return await MountdCli.RunAsync(args[1..]);
}

// The root half of Settings > Bluetooth, also this binary: --btd serve.
if (args.Length >= 1 && args[0] == "--btd")
{
    return await Couchbox.Launcher.Bluetooth.BtdCli.RunAsync(args[1..]);
}

// The root half of the Store, also this binary: --appsd serve.
if (args.Length >= 1 && args[0] == "--appsd")
{
    return await AppsdCli.RunAsync(args[1..]);
}

// The root half of Install to this PC, also this binary: --installer run|reboot.
if (args.Length >= 1 && args[0] == "--installer")
{
    return await InstallCli.RunAsync(args[1..]);
}

var builder = WebApplication.CreateBuilder(args);
Couchbox.Launcher.LauncherShutdown.Configure(builder.Services);

var keyDirectory = Environment.GetEnvironmentVariable("COUCHBOX_KEYS");
if (string.IsNullOrWhiteSpace(keyDirectory) && Directory.Exists("/var/lib/couchbox"))
{
    keyDirectory = "/var/lib/couchbox/keys";
}

if (!string.IsNullOrWhiteSpace(keyDirectory))
{
    Directory.CreateDirectory(keyDirectory);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
}

// App pieces (0.6.47): Retro Games and Plex Player screens are separate pieces, one copy of each picked here (the newer of the one in the
// image and an installed one that fits this Couchbox) and loaded before the launcher serves anything.
var appStateStore = new AppState(AppsPaths.Default);
var gracefulShutdown = new GracefulShutdown();
var loadedAssemblies = new List<System.Reflection.Assembly>();
var appSelections = AppHost.Load(AppsPaths.Default, appStateStore, AppApi.Supported, builder.Services, loadedAssemblies, AppHost.LoadReal);
var appRegistry = new AppRegistry(appSelections, loadedAssemblies);
builder.Services.AddSingleton(appRegistry);
builder.Services.AddSingleton(appStateStore);
builder.Services.AddSingleton(gracefulShutdown);
builder.Services.AddHostedService(sp => new AppTrialRefund(sp.GetRequiredService<AppRegistry>(), sp.GetRequiredService<AppState>(), sp.GetRequiredService<GracefulShutdown>()));
builder.Services.AddHostedService(sp => new AppProvenTimer(sp.GetRequiredService<AppRegistry>(), sp.GetRequiredService<AppState>()));

builder.Services.AddSingleton<PieceNotifications>();
builder.Services.AddScoped<LauncherNavigation>();
builder.Services.AddScoped<Couchbox.Launcher.Controls.PadLights>();
builder.Services.AddSingleton(DiagnosticsPaths.Default);
builder.Services.AddSingleton<HardwareReportService>();
builder.Services.AddSingleton(SoundPaths.Default);
builder.Services.AddSingleton<SoundTestService>();
builder.Services.AddSingleton<SoundChoiceStore>();
builder.Services.AddSingleton(Couchbox.Launcher.Controls.ControlsPaths.Default);
builder.Services.AddSingleton<Couchbox.Launcher.Controls.ControlsStore>();
builder.Services.AddSingleton(Couchbox.Launcher.HomeTiles.HomeOrderPaths.Default);
builder.Services.AddSingleton<Couchbox.Launcher.HomeTiles.HomeOrderStore>();
builder.Services.AddSingleton(ShareChoicePaths.Default);
builder.Services.AddSingleton<ShareChoiceService>();
builder.Services.AddSingleton(Couchbox.Launcher.Look.LookPaths.Default);
Couchbox.Launcher.Look.RotationWiring.AddRotatingBackgrounds(builder.Services);
builder.Services.AddSingleton(PinPaths.Default);
builder.Services.AddSingleton<PinStore>();
builder.Services.AddSingleton<PinSession>();
builder.Services.AddSingleton(ShareContext.Default);
builder.Services.AddHostedService<ShareSendService>();
builder.Services.AddSingleton(UpdatePaths.Default);
static AppUpdateContext UpdateContext(IServiceProvider sp) => new(
    sp.GetRequiredService<AppsPaths>(), sp.GetRequiredService<UpdateService>().CurrentVersion, AppApi.Supported, sp.GetRequiredService<AppState>());
builder.Services.AddSingleton<IUpdateChecker>(sp =>
{
    var updatePaths = sp.GetRequiredService<UpdatePaths>();
    return new FeedClient(updatePaths, cachePath: updatePaths.LauncherFeedCacheFile, listCachePath: updatePaths.LauncherListCacheFile, rootListPath: updatePaths.RootListCacheFile);
});
builder.Services.AddSingleton(sp => new UpdateService(
    sp.GetRequiredService<UpdatePaths>(),
    sp.GetRequiredService<IUpdateChecker>(),
    apps: sp.GetRequiredService<IAppsClient>(),
    appReport: () => AppUpdates.Report(sp.GetRequiredService<ICatalogSource>(), sp.GetRequiredService<AppsPaths>(), Catalog.CurrentArch(), UpdateContext(sp)),
    // "Update now" never updates Plex while it is open.
    appRunning: id => (id == AppsCore.PlexId && sp.GetRequiredService<PlexPlayer>().IsRunning) || (id == SteamApp.Id && sp.GetRequiredService<SteamPlayer>().IsRunning),
    launcherStale: () => sp.GetRequiredService<AppRegistry>().IsStale(sp.GetRequiredService<AppsPaths>(), sp.GetRequiredService<AppState>())
        && !sp.GetRequiredService<GamePlayer>().IsPlaying && !sp.GetRequiredService<PlexPlayer>().IsRunning && !sp.GetRequiredService<SteamPlayer>().IsRunning,
    refreshAppList: async ct =>
    {
        // Ask the helper to fetch the signed online list, then wait (a few seconds at most) for it to write down how it went.
        var paths = sp.GetRequiredService<AppsPaths>();
        var before = FeedState.Read(paths)?.LastAttemptAt;
        await sp.GetRequiredService<IAppsClient>().RefreshFeedAsync(ct);
        for (var i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            await Task.Delay(500, ct);
            if (FeedState.Read(paths)?.LastAttemptAt is { } now && now != before)
            {
                return;
            }
        }
    }));
builder.Services.AddSingleton(RemotePaths.Default);
builder.Services.AddSingleton(sp => new RemoteMode(sp.GetRequiredService<RemotePaths>()));
builder.Services.AddSingleton(InstallPaths.Default);
builder.Services.AddSingleton(sp => new InstallService(sp.GetRequiredService<InstallPaths>()));
// COUCHBOX_NET_MOCK=1 (or =nowifi) swaps the root service for an in-process fake.
var netMock = Environment.GetEnvironmentVariable("COUCHBOX_NET_MOCK");
if (!string.IsNullOrWhiteSpace(netMock) && netMock != "0")
{
    builder.Services.AddSingleton<INetClient>(MockNetClient.FromEnvironment(netMock));
}
else
{
    builder.Services.AddSingleton<INetClient>(new SocketNetClient());
}

// COUCHBOX_FOLDERS_MOCK=1 swaps the folder helper for an in-process fake with two sample folders.
if (Environment.GetEnvironmentVariable("COUCHBOX_FOLDERS_MOCK") is { Length: > 0 } foldersMock && foldersMock != "0")
{
    var mockFolders = new MockFolderClient(
        new FolderItem("unas-movies", "UNAS Movies", FolderTypes.Nfs, FolderAccess.ReadOnly, "Movies, shows and music", FolderState.Online, null, false),
        new FolderItem("games", "Games", FolderTypes.Smb, FolderAccess.ReadOnly, "ROMs", FolderState.Offline, null, true));

    // "Find on my network" in the dev mode: a NAS that wants mark / secret, and a PC that lets guests look.
    mockFolders.Servers = [new DiscoveredServer("192.168.1.20", "UNAS"), new DiscoveredServer("192.168.1.30", "DESKTOP-PC")];
    mockFolders.DiscoverPolls = 3;
    mockFolders.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Movies", "Shows", "Games"], "mark", "secret");
    mockFolders.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Public", "Downloads"]);
    builder.Services.AddSingleton<IFolderClient>(mockFolders);
}
else
{
    builder.Services.AddSingleton<IFolderClient>(new SocketFolderClient());
}

// COUCHBOX_BT_MOCK=1 (or =noradio) swaps the Bluetooth helper for an in-process fake.
if (Environment.GetEnvironmentVariable("COUCHBOX_BT_MOCK") is { Length: > 0 } btMock && btMock != "0")
{
    builder.Services.AddSingleton<IBtClient>(MockBtClient.FromEnvironment(btMock));
}
else
{
    builder.Services.AddSingleton<IBtClient>(new SocketBtClient());
}

// The Store and Games. COUCHBOX_APPS_MOCK=1 swaps the root helper for an in-process fake.
builder.Services.AddSingleton(AppsPaths.Default);
builder.Services.AddSingleton(GamesPaths.Default);
// The list the Store shows: the one in the image or a newer one from the signed feed, read and verified here.
// COUCHBOX_CATALOG=path (development) shows a plain catalog file instead.
builder.Services.AddSingleton<ICatalogSource>(sp => Environment.GetEnvironmentVariable("COUCHBOX_CATALOG") is { Length: > 0 } custom
    ? new FixedCatalogSource(Catalog.Load(custom))
    : new CatalogProvider(sp.GetRequiredService<AppsPaths>()));
if (Environment.GetEnvironmentVariable("COUCHBOX_APPS_MOCK") is { Length: > 0 } appsMock && appsMock != "0")
{
    var mockApps = new MockAppsClient();
    builder.Services.AddSingleton<IAppsClient>(mockApps);
    builder.Services.AddSingleton<IRebootClient>(mockApps);
    builder.Services.AddSingleton<ITailscaleClient>(new MockTailscaleClient());
}
else
{
    var socketApps = new SocketAppsClient();
    builder.Services.AddSingleton<IAppsClient>(socketApps);
    builder.Services.AddSingleton<ITailscaleClient>(socketApps);
    builder.Services.AddSingleton<IRebootClient>(socketApps);
}

// The game library, box art, the game runners, controller maps and the systems list belong to the Retro Games app piece (0.6.50, shared app API 3) and are registered by it.
builder.Services.AddSingleton(sp => new RomsFolderStore(sp.GetRequiredService<GamesPaths>()));
builder.Services.AddSingleton(sp => new RomsFolderService(
    sp.GetRequiredService<IFolderClient>(), FolderPaths.Default, sp.GetRequiredService<RomsFolderStore>(), sp.GetRequiredService<AppsPaths>()));
builder.Services.AddSingleton(new ScreenScraperLoginStore());
// Hardware detection (0.6.45): what this box is made of (hardware.json), and the Retro Games Systems matrix built on it.
builder.Services.AddSingleton(HardwarePaths.Default);
builder.Services.AddSingleton(sp => new HardwareStore(sp.GetRequiredService<HardwarePaths>()));
builder.Services.AddSingleton<IHardwareSource>(sp =>
{
    var paths = sp.GetRequiredService<HardwarePaths>();
    return paths.FixtureDir is { } dir
        ? new FixtureHardwareSource(dir)
        : new SystemHardwareSource(paths, () => sp.GetRequiredService<UpdatePaths>().DetectTarget());
});
builder.Services.AddSingleton(sp => new SystemNeedsLoader(sp.GetRequiredService<HardwarePaths>(), sp.GetServices<ISystemNeedsSource>()));
builder.Services.AddSingleton(sp => new HardwareService(sp.GetRequiredService<HardwareStore>(), sp.GetRequiredService<IHardwareSource>()));
builder.Services.AddSingleton(sp =>
{
    SystemNeeds? needs = null;
    var loader = sp.GetRequiredService<SystemNeedsLoader>();
    return new SystemSwitches(
        // The systems come from the apps that bring games (Retro Games), none when no such app is installed.
        () => sp.GetServices<IGameSystemSource>().SelectMany(s => s.ChipSystems).ToList(),
        sp.GetRequiredService<HardwareService>(),
        () => needs ??= loader.Load(),
        new SystemSwitchStore(sp.GetRequiredService<GamesPaths>()));
});
builder.Services.AddHostedService(sp => new HardwareBootCheck(
    sp.GetRequiredService<HardwareService>(),
    () => sp.GetRequiredService<GamePlayer>().IsPlaying || sp.GetRequiredService<PlexPlayer>().IsRunning || sp.GetRequiredService<SteamPlayer>().IsInFront));
builder.Services.AddSingleton(sp => new LeaveGameStore(sp.GetRequiredService<GamesPaths>()));
builder.Services.AddSingleton(sp => new EvdevGameInput(sp.GetRequiredService<GamesPaths>().InputDir));
builder.Services.AddSingleton<TidyGate>();
// Tidy-up (the Games library: GameTidyService and TidyJobs) is part of the Retro Games app piece and registered by it (0.6.48).
builder.Services.AddSingleton<LastPad>();
// One app at a time: Retro Games and Plex share this, so a game and Plex can never run together.
builder.Services.AddSingleton<RunGate>();
builder.Services.AddSingleton(sp => new GamePlayer(
    // Filtered emulator log lines (sound/video setup, warnings, errors; no paths) go to the journal via stdout,
    // but only for a game started while Diagnostic mode is on.
    new FlatpakGameRunner(log: Console.WriteLine, stdinCommands: true),
    sp.GetRequiredService<EvdevGameInput>(),
    sp.GetRequiredService<GamesPaths>(),
    sp.GetRequiredService<AppsPaths>(),
    leave: sp.GetRequiredService<LeaveGameStore>(),
    sound: sp.GetRequiredService<SoundPaths>(),
    tidy: sp.GetRequiredService<TidyGate>(),
    lastPad: sp.GetRequiredService<LastPad>(),
    // The Loading card shows the same picture as the Games page tile; a file that is already on the box, never fetched here.
    art: game => sp.GetServices<IGameLoadingArt>().Select(a => a.LocalArtFile(game)).FirstOrDefault(f => f is not null),
    diagnosticsOn: () =>
    {
        var remote = sp.GetRequiredService<RemoteMode>();
        return remote.ReadStatus().IsActive(remote.Now);
    },
    gate: sp.GetRequiredService<RunGate>(),
    // A system that is switched off in Retro Games, Systems never starts.
    systemOn: id => sp.GetRequiredService<SystemSwitches>().IsOn(id),
    // The runners apps bring (0.6.50, shared app API 3): Retro Games brings RetroArch; another system's emulator is one more engine.
    engines: () => sp.GetServices<IGameEngine>().ToList()));
// Plex (Plex HTPC from the Store, pc only): run as this user like a game, leaves by typing Plex's own exit key into it.
builder.Services.AddSingleton(sp => new PlexPlayer(
    new FlatpakGameRunner(),
    sp.GetRequiredService<EvdevGameInput>(),
    new XTestKeyInjector(Console.WriteLine),
    sp.GetRequiredService<GamesPaths>(),
    sp.GetRequiredService<AppsPaths>(),
    sp.GetRequiredService<RunGate>(),
    log: Console.WriteLine,
    leave: sp.GetRequiredService<LeaveGameStore>(),
    sound: sp.GetRequiredService<SoundPaths>(),
    vaapi: new PlexVaapi(sp.GetRequiredService<AppsPaths>(), log: Console.WriteLine),
    // Never start Plex while the Store helper installs, updates or removes it.
    appsBusy: async ct =>
    {
        var status = await sp.GetRequiredService<IAppsClient>().StatusAsync(ct);
        return status is { Running: true, Id: AppsCore.PlexId };
    }));
// Steam (Flathub Steam from the Store, pc only, 0.6.65): Big Picture under cage like Plex. Home, F12 or the held leave buttons take it away from the
// screen; it keeps running hidden while a download runs. Guide stays Steam's.
builder.Services.AddSingleton(sp => new SteamPrefs(sp.GetRequiredService<AppsPaths>()));
builder.Services.AddHostedService(sp => new SteamBackground(sp.GetRequiredService<SteamPlayer>(), sp.GetRequiredService<SteamPrefs>()));
builder.Services.AddSingleton(sp => new SteamPlayer(
    new FlatpakGameRunner(log: Console.WriteLine),
    sp.GetRequiredService<EvdevGameInput>(),
    new X11SteamWindows(Console.WriteLine),
    sp.GetRequiredService<GamesPaths>(),
    sp.GetRequiredService<AppsPaths>(),
    sp.GetRequiredService<RunGate>(),
    log: Console.WriteLine,
    leave: sp.GetRequiredService<LeaveGameStore>(),
    focus: new FootFocusRestore(GameEnvironment.RuntimeDir(sp.GetRequiredService<GamesPaths>()), log: Console.WriteLine),
    prefs: sp.GetRequiredService<SteamPrefs>(),
    // Never start Steam while the Store helper installs, updates or removes it.
    appsBusy: async ct =>
    {
        var status = await sp.GetRequiredService<IAppsClient>().StatusAsync(ct);
        return status is { Running: true, Id: SteamApp.Id };
    }));
// Retro Games > Settings > Test game sound: the chime through the same sandbox and device as a game (the stderr is kept for its reason).
// Installed apps with something new (Retro Games after an OS update) are updated by themselves while nothing is playing:
// shortly after the launcher starts (an OS update can bring new app parts), then only in the nightly window (02:50 to 03:50
// America/Chicago, ahead of the overnight OS update) while the box is idle. Same update the Store's Update button runs, without the PIN.
builder.Services.AddHostedService(sp => new AutoAppUpdater(
    sp.GetRequiredService<ICatalogSource>(),
    sp.GetRequiredService<IAppsClient>(),
    sp.GetRequiredService<AppsPaths>(),
    gameRunning: () => sp.GetRequiredService<GamePlayer>().IsPlaying,
    osUpdateBusy: () => sp.GetRequiredService<UpdateService>().Busy,
    lastInput: () => AutoAppUpdater.ReadLastInput(sp.GetRequiredService<UpdatePaths>()),
    plexRunning: () => sp.GetRequiredService<PlexPlayer>().IsRunning || sp.GetRequiredService<SteamPlayer>().IsRunning,
    context: () => UpdateContext(sp),
    // While Diagnostic mode is on, apps wait for the maintainer's OK like Couchbox does: nothing installs by itself.
    diagnosticOn: () =>
    {
        var remote = sp.GetRequiredService<RemoteMode>();
        return remote.ReadStatus().IsActive(remote.Now);
    },
    afterUpdates: () => sp.GetRequiredService<UpdateService>().RestartLauncherIfStaleAsync()));

// Notifications over everything (0.6.64): off until turned on in Settings. While off nothing listens, nothing is drawn and no token exists.
// An app inside the launcher takes IToastSink and calls Post; Radarr, Sonarr, Lidarr and Home Assistant post to port 8765.
builder.Services.AddSingleton(ToastPaths.Default);
builder.Services.AddSingleton(sp => new ToastSettingsStore(sp.GetRequiredService<ToastPaths>()));
builder.Services.AddSingleton(sp => new ToastTokenStore(sp.GetRequiredService<ToastPaths>()));
builder.Services.AddSingleton(sp => new ToastService(
    new LazyToastPresenter(() => new XToastPresenter(Console.WriteLine)),
    new AplayChime(sp.GetRequiredService<ToastPaths>(), sp.GetRequiredService<SoundPaths>(), log: Console.WriteLine),
    new ToastPauseSource(
        () => sp.GetRequiredService<GamePlayer>().IsPlaying || sp.GetRequiredService<RunGate>().Owner == RunGate.Game,
        () => sp.GetRequiredService<PlexPlayer>().IsRunning,
        Path.Combine(PlexApp.DataRoot(sp.GetRequiredService<AppsPaths>()), "data", "plex", "Logs", "Plex HTPC.log"))));
builder.Services.AddSingleton<IToastSink>(sp => sp.GetRequiredService<ToastService>());
builder.Services.AddSingleton(sp => new ToastDoor(sp.GetRequiredService<ToastService>(), sp.GetRequiredService<ToastTokenStore>()));
builder.Services.AddSingleton(sp => new ToastController(
    sp.GetRequiredService<ToastSettingsStore>(),
    sp.GetRequiredService<ToastTokenStore>(),
    sp.GetRequiredService<ToastService>(),
    sp.GetRequiredService<ToastDoor>(),
    int.TryParse(Environment.GetEnvironmentVariable("COUCHBOX_TOAST_PORT"), out var toastPort) && toastPort is > 0 and < 65536 ? toastPort : ToastPaths.Port));
builder.Services.AddHostedService<ToastPump>();

// Web settings: a second, LAN-only web host that reuses the singletons above. Off until turned on from the TV.
builder.Services.AddSingleton<FolderChangeNotifier>();
builder.Services.AddSingleton(WebSettingsPaths.Default);
builder.Services.AddSingleton(sp => new WebSettingsService(
    sp.GetRequiredService<WebSettingsPaths>(),
    sp.GetRequiredService<PinStore>(),
    new WebDoor(new WebShared(
        sp.GetRequiredService<PinStore>(),
        sp.GetRequiredService<IFolderClient>(),
        sp.GetRequiredService<UpdateService>(),
        sp.GetRequiredService<FolderChangeNotifier>(),
        sp.GetRequiredService<RemoteMode>(),
        sp.GetRequiredService<Couchbox.Launcher.Look.LookStore>(),
        sp.GetRequiredService<RomsFolderService>(),
        sp.GetRequiredService<Couchbox.Launcher.Controls.ControlsStore>(),
        sp.GetRequiredService<Couchbox.Launcher.Look.RotationControl>(),
        // The computer web pages of each app come from the app piece in use (0.6.48): its tiles and pages show only while it is installed.
        sp.GetServices<IWebPart>().ToList(),
        WebParts.Absent(sp.GetRequiredService<AppRegistry>(), sp.GetServices<IWebPart>()),
        sp.GetService<IRebootClient>(),
        sp.GetRequiredService<ToastController>())),
    tailnetWanted: new TailnetDoorFlag(sp.GetRequiredService<AppsPaths>()).IsWanted));
// The Tailscale web switch opens the same door for the tailnet; looked at every couple of seconds, in the background.
builder.Services.AddHostedService(sp => new TailnetDoorWatcher(sp.GetRequiredService<WebSettingsService>()));

builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// First boot with no stored choice: ask before the tiles. Only a page load of "/".
app.Use(async (context, next) =>
{
    var share = context.RequestServices.GetRequiredService<ShareChoiceService>();
    if (share.BeginBootAskIfNeeded(context.Request.Method, context.Request.Path.Value ?? "", context.Request.Headers.Accept.ToString()))
    {
        context.Response.Redirect("/settings/help");
        return;
    }

    await next();
});

app.UseAntiforgery();
app.UseStaticFiles();
app.MapStaticAssets();
// Endpoints the apps bring (Retro Games: the box art) are mapped here (shared app API 3).
foreach (var part in app.Services.GetServices<IAppEndpoints>())
{
    part.Map(app);
}
Couchbox.Launcher.Look.LookEndpoint.Map(app);
app.MapGet("/health", () => Results.Json(new { status = "ok" }));
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(appRegistry.Assemblies.ToArray());

// An app with no screens right now (needs a Couchbox update, or could not start): a page load of its addresses (the browser
// reloading there) goes to Home. Opening its tile from Home shows the plain sentence instead (Routes.razor).
foreach (var unavailable in appRegistry.Selections.Where(s => !s.Loaded))
{
    foreach (var route in unavailable.Routes)
    {
        app.MapGet(route, () => Results.Redirect("/"));
        app.MapGet(route + "/{**rest}", () => Results.Redirect("/"));
    }
}

// Look at the disks once at startup; Settings looks again whenever it opens.
app.Lifetime.ApplicationStarted.Register(() =>
{
    try
    {
        app.Services.GetRequiredService<InstallService>().Detect();
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"couchbox-launcher: could not look at the disks: {e.Message}");
    }
});

// Open the LAN door at startup if it was left on. In the background: it never slows the TV, and a failure
// (port 80 busy or refused) is only logged and shown on the Web settings page.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var web = app.Services.GetRequiredService<WebSettingsService>();
    _ = Task.Run(async () =>
    {
        try
        {
            await web.StartupAsync();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: web settings did not start: {e.Message}");
        }
    });
});

// Open the notifications port at startup only if Notifications were left on.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var toasts = app.Services.GetRequiredService<ToastController>();
    _ = Task.Run(async () =>
    {
        try
        {
            await toasts.StartupAsync();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: notifications did not start: {e.Message}");
        }
    });
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        app.Services.GetRequiredService<ToastController>().ShutdownAsync().Wait(TimeSpan.FromSeconds(3));
    }
    catch (Exception)
    {
        // Closing anyway.
    }

    try
    {
        app.Services.GetRequiredService<WebSettingsService>().ShutdownAsync().Wait(TimeSpan.FromSeconds(5));
    }
    catch (Exception)
    {
        // Closing anyway.
    }
});

app.Lifetime.ApplicationStarted.Register(() =>
    Console.WriteLine("couchbox-launcher: listening on http://127.0.0.1:8080"));

app.Run();
return 0;
