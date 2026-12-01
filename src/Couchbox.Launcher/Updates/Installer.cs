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
public sealed class Installer(SlotHelper helper, StatusWriter status, HttpMessageHandler? handler = null)
{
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

        status.Set(StatusFile.Downloading, version, 0);

        var sumsText = await GetTextAsync(offer.SumsUrl, cancellation);
        var sums = Sha256Sums.Parse(sumsText);
        if (!sums.TryGetValue(offer.PayloadName, out var expected))
        {
            throw new UpdateException($"{ReleaseFeed.SumsName} has no entry for {offer.PayloadName}");
        }

        var slot = await helper.InactiveAsync();
        var device = await helper.DeviceAsync(slot);
        // Takes the slot's old boot entry away first, so a half-written slot can never be picked.
        await helper.PrepareAsync(slot);

        var actual = await StreamToDeviceAsync(offer.PayloadUrl, device, version, cancellation);
        if (!Sha256Sums.Matches(expected, actual))
        {
            throw new UpdateException("the download did not match its checksum");
        }

        status.Set(StatusFile.Installing, version, 100);
        using (status.Heartbeat())
        {
            // Only now, with the hash verified, does the slot become bootable.
            beforeActivate(slot);
            await helper.ActivateAsync(slot, version);
        }

        return slot;
    }

    private async Task<string> GetTextAsync(string url, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await _http.GetAsync(url, limit.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(limit.Token);
    }

    private async Task<string> StreamToDeviceAsync(string url, string device, string version, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength ?? 0;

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
                    var percent = length > 0 ? (int)Math.Min(99, total * 100 / length) : 0;
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        status.Set(StatusFile.Downloading, version, percent);
                    }
                },
                Stall,
                cancellation);
            process.StandardInput.Close();
        }
        catch
        {
            TryKill(process);
            throw;
        }

        await process.WaitForExitAsync(cancellation);
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine(await errorText);
            throw new UpdateException($"writing the new system failed ({process.ExitCode})");
        }

        return actual;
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
