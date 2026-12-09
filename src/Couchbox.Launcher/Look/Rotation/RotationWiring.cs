using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Look;

/// <summary>Puts rotating backgrounds together for the launcher: one place that knows how the parts fit.</summary>
public static class RotationWiring
{
    public static IServiceCollection AddRotatingBackgrounds(this IServiceCollection services)
    {
        services.AddSingleton(sp => new RotationKeyStore(sp.GetRequiredService<LookPaths>().Directory));
        services.AddSingleton(sp =>
        {
            var keys = sp.GetRequiredService<RotationKeyStore>();
            return new RotationSettingsStore(sp.GetRequiredService<LookPaths>().Directory, kind => keys.Has(kind));
        });
        services.AddSingleton(sp => new RotationCache(Path.Combine(sp.GetRequiredService<LookPaths>().Directory, "rotation"), TimeProvider.System));
        services.AddSingleton(sp =>
        {
            // Redirects are followed by RotationHttp itself, one hop at a time, only to the source's own hosts.
            var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = RotationLimits.RequestTimeout })
            {
                Timeout = RotationLimits.RequestTimeout + TimeSpan.FromSeconds(5),
            };
            return new RotationHttp(client, sp.GetRequiredService<UpdateService>().CurrentVersion.ToString());
        });
        services.AddSingleton(sp => new PicturesFolderService(
            sp.GetRequiredService<IFolderClient>(), FolderPaths.Default, sp.GetRequiredService<RotationSettingsStore>()));
        services.AddSingleton(sp =>
        {
            var http = sp.GetRequiredService<RotationHttp>();
            var keys = sp.GetRequiredService<RotationKeyStore>();
            var settings = sp.GetRequiredService<RotationSettingsStore>();
            var time = TimeProvider.System;
            var imageGap = TimeSpan.FromSeconds(2);
            IRotationSource[] sources =
            [
                new NasaSource(http, new SourceGate(time, RotationLimits.NasaGap, RotationLimits.NasaPerHour), time),
                new WikimediaSource(http, new SourceGate(time, RotationLimits.WikimediaGap, RotationLimits.WikimediaPerHour), time),
                new UnsplashSource(
                    http,
                    new SourceGate(time, RotationLimits.UnsplashGap, RotationLimits.UnsplashSearchesPerHour),
                    new SourceGate(time, TimeSpan.Zero, RotationLimits.UnsplashCallsPerHour),
                    new SourceGate(time, imageGap, 60),
                    keys,
                    time),
                new PexelsSource(http, new SourceGate(time, RotationLimits.PexelsGap, RotationLimits.PexelsPerHour), new SourceGate(time, imageGap, 60), keys, time),
                new FolderSource(sp.GetRequiredService<PicturesFolderService>(), () => settings.Current),
            ];
            return new RotationEngine(
                settings,
                sp.GetRequiredService<RotationCache>(),
                sources,
                time,
                () => DiskRoom.Read(sp.GetRequiredService<LookPaths>().Directory));
        });
        services.AddSingleton(sp => new RotationKeyChecker(sp.GetRequiredService<RotationHttp>()));
        services.AddSingleton<RotationControl>();
        services.AddSingleton(sp =>
        {
            var store = new LookStore(sp.GetRequiredService<LookPaths>());
            var engine = sp.GetRequiredService<RotationEngine>();
            engine.Changed += store.RaiseChanged;
            // Switching rotation on or off changes what Home shows, too.
            sp.GetRequiredService<RotationSettingsStore>().Changed += store.RaiseChanged;
            store.Rotation = engine;
            return store;
        });
        services.AddHostedService(sp => new RotationService(sp.GetRequiredService<RotationEngine>(), sp.GetRequiredService<RotationSettingsStore>()));
        return services;
    }
}
