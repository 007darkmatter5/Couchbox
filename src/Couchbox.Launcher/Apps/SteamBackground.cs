using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// "Keep Steam running for faster game launches" (0.6.70, off by default): a little after the launcher starts, and whenever the choice changes in
/// Steam's settings, Steam is started without a window (or let go). Steam itself is not started otherwise until a game or the Steam tile is picked.
/// </summary>
public sealed class SteamBackground(SteamPlayer player, SteamPrefs prefs, TimeSpan? bootDelay = null) : BackgroundService
{
    public static readonly TimeSpan DefaultBootDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        void OnChanged() => _ = Task.Run(() => player.ApplyKeepRunningAsync(prefs.KeepRunning), CancellationToken.None);
        prefs.Changed += OnChanged;
        try
        {
            await Task.Delay(bootDelay ?? DefaultBootDelay, stoppingToken);
            if (prefs.KeepRunning)
            {
                _ = await player.StartBackgroundAsync(stoppingToken);
            }

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            prefs.Changed -= OnChanged;
        }
    }
}
