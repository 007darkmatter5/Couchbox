using System.Diagnostics;
using System.Net.Http.Headers;

namespace Couchbox.Launcher.Updates;

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Runs the privileged slot helper (/usr/lib/couchbox/slot).</summary>
public sealed class SlotHelper(UpdatePaths paths)
{
    public async Task<string> RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(paths.SlotHelper);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi) ?? throw new UpdateException("could not start the slot helper");
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        var errorText = await error;
        if (!string.IsNullOrWhiteSpace(errorText))
        {
            Console.Error.WriteLine(errorText.TrimEnd());
        }

        if (process.ExitCode != 0)
        {
            throw new UpdateException($"slot {string.Join(' ', args)} failed ({process.ExitCode})");
        }

        return output.Trim();
    }

    public Task<string> CurrentAsync() => RunAsync("current");

    public Task<string> InactiveAsync() => RunAsync("inactive");

    public Task<string> DeviceAsync(string slot) => RunAsync("device", slot);

    public Task PrepareAsync(string slot) => RunAsync("prepare", slot);

    public Task ActivateAsync(string slot, string version) => RunAsync("activate", slot, version);

    public Task CommitAsync() => RunAsync("commit");
}

/// <summary>
/// Streams one release payload into the inactive slot and verifies it. The
/// payload never touches the disk as a file: bytes go from HTTPS through a
/// SHA-256 and into <c>xz -dc</c>, which writes the partition.
/// </summary>
public sealed class Installer(
    SlotHelper helper,
    StatusWriter status,
    HttpMessageHandler? handler = null,
    string sysfsBlockDir = "/sys/class/block",
    TimeProvider? time = null,
    TimeSpan? pollEvery = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _pollEvery = pollEvery ?? TimeSpan.FromSeconds(1);

    private readonly HttpClient _http = FeedClient.CreateHttp(handler);

    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Returns the slot that now holds the new version, already marked to be tried on the next boot.
    /// <paramref name="beforeActivate"/> runs after the checksum passed and just before the slot
    /// becomes bootable, so the "pending" record exists before any boot can happen.
    /// </summary>
    public async Task<string> InstallAsync(
        UpdateOffer offer,
        bool allowHttp,
        Action<string> beforeActivate,
        CancellationToken cancellation)
    {
        var version = offer.Version.ToString();
        if (!ReleaseFeed.UrlAllowed(offer.PayloadUrl, allowHttp) || !ReleaseFeed.UrlAllowed(offer.SumsUrl, allowHttp))
        {
            throw new UpdateException("refusing a download that is not HTTPS");
        }

        // The screen must never see a quiet status: keep it fresh until Restarting or a failure.
        using var beat = status.Heartbeat();
        status.Set(StatusFile.Downloading, version, 0);

        var sumsBytes = await GetBytesAsync(offer.SumsUrl, cancellation);
        if (offer.SumsSha256 is { } sumsPin
            && !Sha256Sums.Matches(sumsPin, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sumsBytes))))
        {
            throw new UpdateException($"{ReleaseFeed.SumsName} is not the one the update list named; nothing was changed");
        }

        var sumsText = System.Text.Encoding.UTF8.GetString(sumsBytes);
        var sums = Sha256Sums.Parse(sumsText);
        if (!sums.TryGetValue(offer.PayloadName, out var expected))
        {
            throw new UpdateException($"{ReleaseFeed.SumsName} has no entry for {offer.PayloadName}");
        }

        if (offer.PayloadSha256 is { } payloadPin && !Sha256Sums.Matches(payloadPin, expected))
        {
            throw new UpdateException($"{ReleaseFeed.SumsName} disagrees with the update list about {offer.PayloadName}; nothing was changed");
        }

        var uncompressed = Sha256Sums.ParseUncompressedSizes(sumsText).GetValueOrDefault(offer.PayloadName);

        var slot = await helper.InactiveAsync();
        var device = await helper.DeviceAsync(slot);
        // Takes the slot's old boot entry away first, so a half-written slot can never be picked.
        await helper.PrepareAsync(slot);

        var actual = await StreamToDeviceAsync(offer.PayloadUrl, device, version, uncompressed, offer.PayloadSize, cancellation);
        status.Set(StatusFile.Verifying, version);
        if (!Sha256Sums.Matches(expected, actual) || (offer.PayloadSha256 is { } pin && !Sha256Sums.Matches(pin, actual)))
        {
            throw new UpdateException("the download did not match its checksum");
        }

        status.Set(StatusFile.Finishing, version);
        // Only now, with the hash verified, does the slot become bootable.
        beforeActivate(slot);
        await helper.ActivateAsync(slot, version);

        return slot;
    }

    private async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await _http.GetAsync(url, limit.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(limit.Token);
    }

    private async Task<string> StreamToDeviceAsync(
        string url, string device, string version, long uncompressed, long pinnedSize, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength ?? 0;
        if (pinnedSize > 0 && length > pinnedSize)
        {
            throw new UpdateException("the download is bigger than the update list said; nothing was installed");
        }

        var psi = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("set -o pipefail; xz -dc | dd of=\"$1\" bs=4M conv=fsync status=none");
        psi.ArgumentList.Add("couchbox-write");
        psi.ArgumentList.Add(device);

        // The slot is unmounted and only this process writes to it, so the counter now is the baseline.
        var progress = new WriteProgress(device, sysfsBlockDir, uncompressed, _time);
        using var process = Process.Start(psi) ?? throw new UpdateException("could not start xz");
        var errorText = process.StandardError.ReadToEndAsync();
        string actual;
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellation);
            var lastPercent = -1;
            actual = await HashingCopy.CopyAsync(
                body,
                process.StandardInput.BaseStream,
                total =>
                {
                    if (pinnedSize > 0 && total > pinnedSize)
                    {
                        throw new UpdateException("the download is bigger than the update list said; nothing was installed");
                    }

                    // 100 only when the last byte has been read; the next phase is published at once.
                    var percent = length > 0 ? (int)Math.Min(100, total * 100 / length) : 0;
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        status.Set(StatusFile.Downloading, version, percent);
                    }
                },
                Stall,
                cancellation);
            if (lastPercent != 100)
            {
                status.Set(StatusFile.Downloading, version, 100);
            }

            process.StandardInput.Close();
        }
        catch
        {
            TryKill(process);
            throw;
        }

        progress.BeginSaving();
        PublishSaving(version, progress);
        using (var poll = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            var poller = PollSavingAsync(version, progress, poll.Token);
            try
            {
                // xz drains, then dd's final fsync of the whole slot: minutes on a slow stick.
                await process.WaitForExitAsync(cancellation);
            }
            finally
            {
                await poll.CancelAsync();
                await poller;
            }
        }

        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine(await errorText);
            throw new UpdateException($"writing the new system failed ({process.ExitCode})");
        }

        status.Set(StatusFile.Saving, version, progress.HasPercent ? 100 : -1, Elapsed(progress));

        return actual;
    }

    private static int Elapsed(WriteProgress progress) => progress.Sample().ElapsedSeconds;

    private void PublishSaving(string version, WriteProgress progress)
    {
        var (percent, elapsed, stalled) = progress.Sample();
        status.Set(StatusFile.Saving, version, percent, elapsed, stalled);
    }

    /// <summary>Samples the write counter every poll; publishes on change and at least every 2 s.</summary>
    private async Task PollSavingAsync(string version, WriteProgress progress, CancellationToken token)
    {
        var lastKey = (-2, -1, false);
        var lastPublished = _time.GetUtcNow();
        using var timer = new PeriodicTimer(_pollEvery, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                var (percent, elapsed, stalled) = progress.Sample();
                var key = (percent, elapsed / 60, stalled > 0);
                var now = _time.GetUtcNow();
                if (key != lastKey || now - lastPublished >= TimeSpan.FromSeconds(2))
                {
                    lastKey = key;
                    lastPublished = now;
                    status.Set(StatusFile.Saving, version, percent, elapsed, stalled);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }
}
