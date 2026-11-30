using System.Security.Cryptography;

namespace Couchbox.Games;

public sealed record CacheEntry(string Path, string GameId, bool Complete, string? LastPlayed, long Bytes);

/// <summary>
/// Copies a played game onto /var and drops the least recently played copies
/// once the cache would eat the last 8 GiB of free space, or pass 100 GiB.
/// </summary>
public static class RomCache
{
    public const long CeilingBytes = 100L * 1024 * 1024 * 1024;
    public const long ReserveBytes = 8L * 1024 * 1024 * 1024;
    public const string OfflineLine = "The game shelf is offline. Showing the games stored on this box.";
    public const string DamagedLine = "This copy on the box was damaged. It will be copied again when the shelf is back.";

    public static long Budget(long freeBytes, long usedBytes, long ceiling = CeilingBytes, long reserve = ReserveBytes)
    {
        var room = usedBytes + Math.Max(0, freeBytes - reserve);
        return Math.Min(ceiling, room);
    }

    public static IReadOnlyList<CacheEntry> ChooseEvictions(
        IReadOnlyList<CacheEntry> entries,
        long budget,
        string? runningGameId)
    {
        var pinned = entries
            .Where(entry => entry.Complete)
            .OrderByDescending(entry => entry.LastPlayed ?? "", StringComparer.Ordinal)
            .Take(8)
            .Select(entry => entry.Path)
            .ToHashSet(StringComparer.Ordinal);
        var oldestFirst = entries.OrderBy(entry => entry.LastPlayed ?? "", StringComparer.Ordinal).ToList();
        var victims = new List<CacheEntry>();
        victims.AddRange(oldestFirst.Where(entry => !entry.Complete && entry.GameId != runningGameId));
        victims.AddRange(oldestFirst.Where(entry => entry.Complete && !pinned.Contains(entry.Path) && entry.GameId != runningGameId));
        victims.AddRange(oldestFirst.Where(entry => entry.Complete && pinned.Contains(entry.Path) && entry.GameId != runningGameId));
        var used = entries.Sum(entry => entry.Bytes);
        var drop = new List<CacheEntry>();
        foreach (var victim in victims)
        {
            if (used <= budget)
            {
                break;
            }

            drop.Add(victim);
            used -= victim.Bytes;
        }

        return drop;
    }

    public static async Task<string?> CopyAsync(string source, string cacheRoot, string system, string extension)
    {
        var partial = Path.Combine(cacheRoot, system, Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        string sha;
        await using (var input = File.OpenRead(source))
        await using (var output = File.Create(partial))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                hash.AppendData(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read));
            }

            sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        var final = Path.Combine(cacheRoot, system, sha + extension);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(partial, final, overwrite: true);
        return final;
    }

    public static bool HashMatchesName(string path)
    {
        var expected = Path.GetFileNameWithoutExtension(path);
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA1.HashData(stream)).ToLowerInvariant();
        return actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
