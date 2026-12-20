using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher;

/// <summary>
/// How long the launcher takes to stop. The page keeps a WebSocket open to it for as long as it is on screen, and the host waits for
/// open connections to finish before it exits: its default wait is 30 seconds, so every restart of the launcher (a new Store app opening
/// its screens, Restart in Settings) sat there for the full 30 seconds before the new launcher could start. Nothing in the launcher needs
/// longer than a moment to close: its state is saved as it changes, and the page reconnects on its own.
/// </summary>
public static class LauncherShutdown
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static IServiceCollection Configure(IServiceCollection services) =>
        services.Configure<HostOptions>(o => o.ShutdownTimeout = Timeout);
}
