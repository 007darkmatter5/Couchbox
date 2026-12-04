using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Launcher.Share;

/// <summary>
/// The send queue on the data partition: one JSON file per item, at most one heartbeat and 20 crashes.
/// Crash files are named crash-&lt;unix ms&gt;-&lt;random&gt;.json, so age and order come from the name.
/// Methods throw on I/O trouble; callers decide to swallow.
/// </summary>
public sealed class ShareQueue(ShareContext ctx)
{
    public const int MaxCrashes = 20;
    public static readonly TimeSpan CrashLifetime = TimeSpan.FromDays(14);

    public string Dir => ctx.Share.QueueDir;

    public string HeartbeatFile => Path.Combine(Dir, "heartbeat.json");

    public bool HasHeartbeat => File.Exists(HeartbeatFile);

    public void Ensure()
    {
        if (Directory.Exists(Dir))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Dir);
        }
        else
        {
            Directory.CreateDirectory(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        GiveToShareOwner(Dir);
    }

    /// <summary>A new heartbeat item replaces a pending one.</summary>
    public void QueueHeartbeat()
    {
        Ensure();
        WriteAtomic(HeartbeatFile, new JsonObject { ["queuedAt"] = ctx.Time.GetUtcNow().ToString("O") }.ToJsonString());
    }

    public void AddCrash(JsonObject fields)
    {
        Ensure();
        var name = $"crash-{ctx.Time.GetUtcNow().ToUnixTimeMilliseconds():D13}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}.json";
        WriteAtomic(Path.Combine(Dir, name), fields.ToJsonString());
        var crashes = Crashes();
        for (var i = 0; i < crashes.Count - MaxCrashes; i++)
        {
            Delete(crashes[i]);
        }
    }

    /// <summary>Crash files, oldest first.</summary>
    public List<string> Crashes()
    {
        if (!Directory.Exists(Dir))
        {
            return [];
        }

        return Directory.EnumerateFiles(Dir, "crash-*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
    }

    public void ExpireCrashes()
    {
        var now = ctx.Time.GetUtcNow();
        foreach (var file in Crashes())
        {
            var parts = Path.GetFileName(file).Split('-');
            if (parts.Length < 3 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
                || now - DateTimeOffset.FromUnixTimeMilliseconds(ms) >= CrashLifetime)
            {
                Delete(file);
            }
        }
    }

    public static JsonObject? Read(string file)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void WriteAtomic(string path, string text)
    {
        var temp = Path.Combine(Dir, $".tmp-{Guid.NewGuid():N}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(text);
            }

            GiveToShareOwner(temp);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            Delete(temp);
            throw;
        }
    }

    /// <summary>When root writes (the exit hooks), hand the file to the share folder's owner so the launcher can delete it.</summary>
    private void GiveToShareOwner(string path)
    {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo("chown") { UseShellExecute = false };
            psi.ArgumentList.Add("--reference=" + ctx.Share.Directory);
            psi.ArgumentList.Add(path);
            using var process = Process.Start(psi);
            if (process is not null && !process.WaitForExit(5000))
            {
                process.Kill();
            }
        }
        catch (Exception)
        {
        }
    }
}
