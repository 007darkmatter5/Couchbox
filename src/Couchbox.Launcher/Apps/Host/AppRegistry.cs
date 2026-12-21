using System.Reflection;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Apps.Host;

/// <summary>What the running launcher knows about its apps: which copy of each is in use. Fixed for the life of the process (changing apps restarts the launcher).</summary>
public sealed class AppRegistry(IReadOnlyList<AppSelection> selections, IReadOnlyList<Assembly> assemblies)
{
    public static AppRegistry Empty { get; } = new([], []);

    public IReadOnlyList<AppSelection> Selections => selections;

    /// <summary>The assemblies whose pages the launcher routes to.</summary>
    public IReadOnlyList<Assembly> Assemblies => assemblies;

    public AppSelection? Find(string id) => selections.FirstOrDefault(s => s.Id == id);

    /// <summary>The version in use ("1.0"), or null when the app has no screens right now.</summary>
    public string? VersionOf(string id) => Find(id)?.Version;

    /// <summary>The app that owns this address (by the routes its manifest lists), or null.</summary>
    public AppSelection? OwnerOf(string path)
    {
        var clean = "/" + path.Split('?', '#')[0].Trim('/');
        return selections.FirstOrDefault(s => s.Routes.Any(r => clean == r || clean.StartsWith(r + "/", StringComparison.Ordinal)));
    }

    /// <summary>True when a copy of an app on disk is newer than the one this launcher opened (a new app piece was installed): the launcher should restart.</summary>
    public bool IsStale(AppsPaths paths, AppState state)
    {
        foreach (var group in AppHost.Discover(paths).GroupBy(c => c.Manifest.Id))
        {
            var usable = group.Where(c => c.Source == AppSource.BuiltIn || !state.IsSetAside(c.Manifest.Id, c.Manifest.Version));
            if (AppHost.Order(usable, AppApi.Supported).FirstOrDefault() is { } best)
            {
                var running = AppManifest.ParseVersion(VersionOf(group.Key));
                if (running is null || best.Manifest.ParsedVersion > running)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The Home tile of an installed Store app stays even while the app's own screens are not on the box yet (a box updated from an image that
    /// carried them: they download on first start). The app's address then belongs to no loaded app, and this says so plainly. Null for any other address.
    /// </summary>
    public static string? GettingReady(string path)
    {
        var clean = "/" + path.Split('?', '#')[0].Trim('/');
        string? name = clean == "/plex" || clean.StartsWith("/plex/", StringComparison.Ordinal) ? "Plex Player"
            : clean == "/games" || clean.StartsWith("/games/", StringComparison.Ordinal) ? "Retro Games"
            : clean == "/recomps" || clean.StartsWith("/recomps/", StringComparison.Ordinal) ? "Recomps"
            : null;
        return name is null ? null : $"{name} is getting ready. Couchbox is downloading it and will try again soon. Press Back and check again in a minute.";
    }

    /// <summary>The plain sentence for an app with no screens (the tile stays; opening it says this).</summary>
    public static string Unavailable(AppSelection app) => app.Problem == AppProblem.NeedsCouchbox
        ? $"{app.Name} needs a Couchbox update."
        : $"{app.Name} can't start right now. Couchbox will try again after the next update.";
}

/// <summary>
/// Once the launcher has stayed up for a minute, the app copies that were used since the last start are trusted
/// ("proven"): until then a copy that keeps stopping the launcher gets set aside after two tries.
/// </summary>
public sealed class AppProvenTimer(AppRegistry registry, AppState state, TimeSpan? after = null) : BackgroundService
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(after ?? Default, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        foreach (var selection in registry.Selections.Where(s => s.Chosen is { Source: AppSource.Installed }))
        {
            state.MarkProven(selection.Id, selection.Chosen!.Manifest.Version);
        }
    }
}

/// <summary>
/// Remembers that this launcher was asked to stop (SIGTERM or SIGINT: a Store install, update or removal restarting it, or the box shutting down or
/// restarting) as opposed to dying (an unhandled exception, a kill, a power cut). It is created before the apps are picked, so a stop request
/// that comes while the apps are still loading is not missed.
/// </summary>
public sealed class GracefulShutdown : IDisposable
{
    private readonly List<System.Runtime.InteropServices.PosixSignalRegistration> _registrations = [];
    private volatile bool _requested;

    public GracefulShutdown(bool listen = true)
    {
        if (!listen)
        {
            return;
        }

        foreach (var signal in new[] { System.Runtime.InteropServices.PosixSignal.SIGTERM, System.Runtime.InteropServices.PosixSignal.SIGINT, System.Runtime.InteropServices.PosixSignal.SIGHUP })
        {
            try
            {
                // The handler only records it: the host's own handler still does the stopping.
                _registrations.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(signal, _ => _requested = true));
            }
            catch (Exception e) when (e is PlatformNotSupportedException or ArgumentException)
            {
            }
        }
    }

    public bool Requested => _requested;

    public void Request() => _requested = true;

    public void Dispose()
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }
    }
}

/// <summary>
/// When the launcher stops on purpose, the apps still on trial get their attempt back: a Store install restarts the launcher while the app
/// installed before it may not have been up for its minute yet, and that is not a crash. A stop that was not asked for does nothing here, so an
/// app that really takes the launcher down is still counted and set aside after <see cref="AppState.TrialLimit"/> starts.
/// </summary>
public sealed class AppTrialRefund(AppRegistry registry, AppState state, GracefulShutdown shutdown) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (shutdown.Requested)
        {
            foreach (var selection in registry.Selections.Where(s => s.Chosen is { Source: AppSource.Installed }))
            {
                var version = selection.Chosen!.Manifest.Version!;
                if (state.Proven(selection.Id) != version)
                {
                    state.RefundTrial(selection.Id, version);
                }
            }
        }

        return Task.CompletedTask;
    }
}
