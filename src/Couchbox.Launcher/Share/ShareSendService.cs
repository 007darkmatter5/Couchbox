using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Share;

/// <summary>
/// The background loop in the launcher: checks the queue every few minutes, and soon after
/// "Share anonymously". Never throws, never blocks the launcher.
/// </summary>
public sealed class ShareSendService : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AcceptDelay = TimeSpan.FromSeconds(5);

    private readonly ShareSender _sender;
    private readonly ShareChoiceService _choice;
    private readonly SemaphoreSlim _wake = new(0);

    public ShareSendService(ShareContext ctx, ShareChoiceService choice)
    {
        _sender = new ShareSender(ctx);
        _choice = choice;
        _choice.Accepted += OnAccepted;
    }

    private void OnAccepted()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception)
        {
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await _sender.RunOnceAsync(stoppingToken);
                if (await _wake.WaitAsync(Every, stoppingToken))
                {
                    await Task.Delay(AcceptDelay, stoppingToken);
                    _sender.QueueHeartbeatNow();
                }
            }
        }
        catch (Exception)
        {
            // Shutdown, or anything unexpected: sharing just stops.
        }
    }

    public override void Dispose()
    {
        _choice.Accepted -= OnAccepted;
        base.Dispose();
    }
}
