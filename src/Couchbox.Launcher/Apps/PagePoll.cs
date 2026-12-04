namespace Couchbox.Launcher.Apps;

/// <summary>Polls a page's view model until the page closes. Nothing but cancellation ends it.</summary>
public static class PagePoll
{
    public static async Task RunAsync(Func<CancellationToken, Task> refresh, TimeSpan every, CancellationToken token, Action<string>? log = null)
    {
        log ??= line => Console.Error.WriteLine(line);
        var seen = new HashSet<string>();

        async Task<bool> Once()
        {
            try
            {
                await refresh(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception e)
            {
                if (seen.Add(e.GetType().Name))
                {
                    log($"couchbox-launcher: store page refresh failed: {e.GetType().Name}");
                }
            }

            return true;
        }

        if (!await Once())
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(every);
            while (await timer.WaitForNextTickAsync(token))
            {
                if (!await Once())
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
