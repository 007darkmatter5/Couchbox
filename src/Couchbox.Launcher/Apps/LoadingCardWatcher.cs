using StbImageSharp;

namespace Couchbox.Launcher.Apps;

/// <summary>Why the Loading card was taken away (or why nothing was done).</summary>
public enum LoadingEnd
{
    /// <summary>The game drew a real picture.</summary>
    Picture,

    /// <summary>The safety timeout: the card is never allowed to stay over a running game.</summary>
    Timeout,

    /// <summary>The game process ended; nothing was sent.</summary>
    GameEnded,

    /// <summary>The player was disposed; nothing was sent.</summary>
    Stopped,
}

/// <summary>Is a frame a real picture? A frame counts when at least 0.3% of the pixels looked at have a channel of 24 or more.</summary>
public static class LoadingPicture
{
    public const byte ChannelMin = 24;
    public const double PixelFraction = 0.003;

    /// <summary>At most about this many pixels are looked at (a grid over the frame): a 4K frame is not walked pixel by pixel.</summary>
    public const int MaxSamples = 65_536;

    /// <summary>Frames over this many pixels are not decoded at all (RetroArch's core frame is far smaller).</summary>
    public const long MaxPixels = 40_000_000;

    /// <summary>Real picture, black picture, or null when the bytes are not a readable PNG (yet).</summary>
    public static bool? IsReal(byte[] png)
    {
        try
        {
            var info = ImageInfo.FromStream(new MemoryStream(png));
            if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 || (long)info.Value.Width * info.Value.Height > MaxPixels)
            {
                return null;
            }

            var image = ImageResult.FromMemory(png, ColorComponents.RedGreenBlue);
            return image.Width > 0 && image.Height > 0 && image.Data.Length >= (long)image.Width * image.Height * 3
                ? IsReal(image.Data, image.Width, image.Height)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>RGB bytes, three per pixel.</summary>
    public static bool IsReal(byte[] rgb, int width, int height)
    {
        var step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)width * height / MaxSamples)));
        var samples = (long)((width + step - 1) / step) * ((height + step - 1) / step);
        var needed = Math.Max(1, (long)Math.Ceiling(samples * PixelFraction));
        long bright = 0;
        for (var y = 0; y < height; y += step)
        {
            var row = y * width * 3;
            for (var x = 0; x < width; x += step)
            {
                var i = row + (x * 3);
                if ((rgb[i] >= ChannelMin || rgb[i + 1] >= ChannelMin || rgb[i + 2] >= ChannelMin) && ++bright >= needed)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Decides when the Loading card goes away. RetroArch draws the card as an overlay from its first frame. This asks RetroArch for a
/// screenshot (the line "SCREENSHOT" on its stdin; with video_gpu_screenshot off the PNG is the core's own frame, without the overlay)
/// and looks at it: the first request 1000 ms after the game started, then every 500 ms (each request stalls RetroArch's main thread while it writes the PNG, which starves the ALSA buffer while the game's first music plays, so they are kept few), each answer waited for up to 250 ms. At the first
/// real picture it writes "OVERLAY_NEXT" once, which switches to the blank overlay. It stops without sending anything when the game
/// ends or it is stopped; after 90 seconds it sends it anyway. It never throws and ends with the game.
/// </summary>
public sealed class LoadingCardWatcher(IRunningGame game, string shotsDir, TimeProvider? time = null, Action<string>? log = null)
{
    public const string ScreenshotCommand = "SCREENSHOT";
    public const string HideCommand = "OVERLAY_NEXT";

    public static readonly TimeSpan FirstRequest = TimeSpan.FromMilliseconds(1000);
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan FileWait = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan FilePoll = TimeSpan.FromMilliseconds(25);
    public static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(90);

    /// <summary>A write of the hide line that failed is tried again this many times in all (it is only counted as sent when it was taken).</summary>
    public const int HideAttempts = 3;

    public const long MaxFrameBytes = 32 * 1024 * 1024;

    private enum Step
    {
        Elapsed,
        Ended,
        Stopped,
    }

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Action<string> _log = log ?? (_ => { });
    private long _start;

    /// <summary>Runs until the card is hidden, the game ends or <paramref name="stop"/> is cancelled. Never throws.</summary>
    public async Task<LoadingEnd> RunAsync(CancellationToken stop)
    {
        _start = _time.GetTimestamp();
        try
        {
            var next = FirstRequest;
            while (true)
            {
                var wait = (next < SafetyTimeout ? next : SafetyTimeout) - Elapsed();
                var step = await WaitAsync(wait, stop);
                if (step != Step.Elapsed)
                {
                    return Finish(step);
                }

                if (Elapsed() >= SafetyTimeout)
                {
                    return await HideAsync(LoadingEnd.Timeout, "timeout", stop);
                }

                next = Elapsed() + Interval;
                ClearShots();
                if (!game.TryWriteLine(ScreenshotCommand))
                {
                    continue;
                }

                var frame = await WaitForFrameAsync(stop);
                if (frame is { } ended)
                {
                    return ended == LoadingEnd.Picture ? await HideAsync(LoadingEnd.Picture, "picture", stop) : Finish(ended == LoadingEnd.GameEnded ? Step.Ended : Step.Stopped);
                }
            }
        }
        catch (Exception e)
        {
            _log($"couchbox-games: loading card check failed ({e.GetType().Name})");
            return LoadingEnd.Stopped;
        }
    }

    private TimeSpan Elapsed() => _time.GetElapsedTime(_start);

    private LoadingEnd Finish(Step step)
    {
        if (step == Step.Ended)
        {
            _log($"couchbox-games: loading card hidden after {(long)Elapsed().TotalMilliseconds} ms (game ended)");
            return LoadingEnd.GameEnded;
        }

        return LoadingEnd.Stopped;
    }

    // Writes the hide line once (again only if the write was not taken) and says so in the log.
    private async Task<LoadingEnd> HideAsync(LoadingEnd result, string why, CancellationToken stop)
    {
        for (var attempt = 0; attempt < HideAttempts; attempt++)
        {
            if (game.TryWriteLine(HideCommand))
            {
                _log($"couchbox-games: loading card hidden after {(long)Elapsed().TotalMilliseconds} ms ({why})");
                return result;
            }

            if (attempt + 1 < HideAttempts)
            {
                var step = await WaitAsync(Interval, stop);
                if (step != Step.Elapsed)
                {
                    return Finish(step);
                }
            }
        }

        _log("couchbox-games: loading card could not be hidden");
        return result;
    }

    // After a request: poll for the answer up to FileWait. null means "no usable frame in time".
    private async Task<LoadingEnd?> WaitForFrameAsync(CancellationToken stop)
    {
        var deadline = Elapsed() + FileWait;
        while (true)
        {
            if (ReadFrame() is { } real)
            {
                return real ? LoadingEnd.Picture : null;
            }

            if (Elapsed() >= deadline)
            {
                return null;
            }

            var step = await WaitAsync(FilePoll, stop);
            if (step != Step.Elapsed)
            {
                return step == Step.Ended ? LoadingEnd.GameEnded : LoadingEnd.Stopped;
            }
        }
    }

    private async Task<Step> WaitAsync(TimeSpan span, CancellationToken stop)
    {
        if (game.Exited.IsCompleted)
        {
            return Step.Ended;
        }

        if (stop.IsCancellationRequested)
        {
            return Step.Stopped;
        }

        if (span <= TimeSpan.Zero)
        {
            return Step.Elapsed;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var delay = Task.Delay(span, _time, cts.Token);
        var done = await Task.WhenAny(delay, game.Exited);
        await cts.CancelAsync();
        if (done != delay)
        {
            return Step.Ended;
        }

        return stop.IsCancellationRequested ? Step.Stopped : Step.Elapsed;
    }

    // Any old answer goes before a request, so a stale frame can never count.
    private void ClearShots()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(shotsDir))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>True: real picture. False: black. Null: nothing readable there (yet).</summary>
    private bool? ReadFrame()
    {
        try
        {
            FileInfo? newest = null;
            foreach (var file in new DirectoryInfo(shotsDir).EnumerateFiles("*.png"))
            {
                // A link is never followed (the game can write in this folder's parent).
                if (file.LinkTarget is null && file.Length is > 0 and <= MaxFrameBytes && (newest is null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc))
                {
                    newest = file;
                }
            }

            if (newest is null)
            {
                return null;
            }

            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return LoadingPicture.IsReal(bytes);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
