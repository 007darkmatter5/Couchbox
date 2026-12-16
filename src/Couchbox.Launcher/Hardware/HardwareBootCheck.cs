using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Hardware;

/// <summary>
/// At every boot, a little after the launcher is up and while nothing is playing: compare the quick fingerprint (processor, graphics,
/// memory) with the saved one, and run the full detection only when it changed or there is no result yet. Never in the way of startup.
/// </summary>
public sealed class HardwareBootCheck(HardwareService hardware, Func<bool> busy, TimeSpan? delay = null, TimeSpan? retry = null, Action<string>? log = null) : BackgroundService
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay ?? StartDelay, stoppingToken);
            // Waits for a game or Plex to end rather than slowing it with the speed test.
            while (busy())
            {
                await Task.Delay(retry ?? TimeSpan.FromSeconds(30), stoppingToken);
            }

            var ran = await hardware.CheckAtBootAsync(stoppingToken);
            (log ?? Console.Error.WriteLine)(ran ? "couchbox-hardware: boot check: the hardware changed or was not known, detection ran" : "couchbox-hardware: boot check: nothing changed");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            (log ?? Console.Error.WriteLine)($"couchbox-hardware: boot check failed: {e.GetType().Name}");
        }
    }
}
