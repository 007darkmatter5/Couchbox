using Couchbox.Launcher.Look;
using Couchbox.Launcher.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Tests.Look;

/// <summary>What Home needs now: the look store (no picture until a test makes one) and the installed version.</summary>
internal static class HomeTestServices
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    /// <summary>Registers LookStore and UpdateService on temp folders under <paramref name="dir"/>; returns the store.</summary>
    public static LookStore Add(IServiceCollection services, string dir, string version = "0.6.21")
    {
        Directory.CreateDirectory(dir);
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(dir, "version"),
            OsRelease = Path.Combine(dir, "os-release"),
            StateDir = Path.Combine(dir, "state"),
            StatusDir = Path.Combine(dir, "status"),
            RunDir = Path.Combine(dir, "run"),
        };
        File.WriteAllText(paths.VersionFile, version + "\n");
        var store = new LookStore(new LookPaths { Directory = Path.Combine(dir, "look") });
        services.AddSingleton(store);
        services.AddSingleton(new UpdateService(paths, new NoChecker()));
        return store;
    }
}
