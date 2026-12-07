using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Web;

/// <summary>
/// Every couple of seconds, in the background: has the Tailscale web switch (or the app itself) changed? Two small files,
/// no network. It can never slow the TV; a failure is only a skipped look.
/// </summary>
public sealed class TailnetDoorWatcher : BackgroundService
{
    private readonly WebSettingsService _web;
    private readonly TimeSpan _every;

    public TailnetDoorWatcher(WebSettingsService web, TimeSpan? every = null)
    {
        _web = web;
        _every = every ?? TimeSpan.FromSeconds(2);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_every);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await _web.RefreshTailnetAsync();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Console.Error.WriteLine($"couchbox-launcher: tailnet door check failed: {e.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
