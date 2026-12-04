using System.Security.Cryptography;

namespace Couchbox.Launcher.Updates;

public static class HashingCopy
{
    /// <summary>
    /// Copy <paramref name="source"/> to <paramref name="destination"/> and return the lowercase hex
    /// SHA-256 of every byte that went through. Nothing is stored on disk by this method.
    /// A read that makes no progress for <paramref name="stall"/> is cancelled.
    /// </summary>
    public static async Task<string> CopyAsync(
        Stream source,
        Stream destination,
        Action<long>? progress = null,
        TimeSpan? stall = null,
        CancellationToken cancellation = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        long total = 0;
        while (true)
        {
            using var readLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            if (stall is { } limit)
            {
                readLimit.CancelAfter(limit);
            }

            var read = await source.ReadAsync(buffer, readLimit.Token);
            if (read == 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellation);
            total += read;
            progress?.Invoke(total);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
