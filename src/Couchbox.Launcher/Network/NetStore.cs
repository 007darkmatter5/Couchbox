using System.Text.Json;

namespace Couchbox.Launcher.Network;

/// <summary>Where the network service reads and writes. Tests point these at a temp directory.</summary>
public sealed record NetPaths
{
    /// <summary>Root-owned, on the data partition. Survives A/B updates.</summary>
    public string DataDir { get; init; } = "/var/lib/couchbox/network";

    /// <summary>Where networkd reads files that are not part of the image.</summary>
    public string NetworkdDir { get; init; } = "/run/systemd/network";

    /// <summary>Group couch may connect to the socket in here.</summary>
    public string SocketDir { get; init; } = "/run/couchbox-net";

    public string SysClassNet { get; init; } = "/sys/class/net";

    public string SocketPath => Path.Combine(SocketDir, "net.sock");

    public string IwdStateDir => Path.Combine(DataDir, "iwd");

    public string ConnectionsFile => Path.Combine(DataDir, "connections.json");

    public string PendingFile => Path.Combine(DataDir, "pending.json");

    /// <summary>Lives in /run: a note that settings were put back, gone after a reboot.</summary>
    public string NoticeFile => Path.Combine(SocketDir, "reverted");

    public static NetPaths Default { get; } = new();
}

public sealed record PendingRecord(string Interface, ConnectionConfig Previous);

/// <summary>Per-connection settings and the unconfirmed change, as small JSON files on the data partition.</summary>
public sealed class NetStore
{
    internal sealed record ConnectionsFile(int Version, Dictionary<string, ConnectionConfig> Connections);

    private readonly NetPaths _paths;

    public NetStore(NetPaths paths) => _paths = paths;

    public Dictionary<string, ConnectionConfig> Load()
    {
        var result = new Dictionary<string, ConnectionConfig>();
        try
        {
            if (!File.Exists(_paths.ConnectionsFile))
            {
                return result;
            }

            var file = JsonSerializer.Deserialize<ConnectionsFile>(File.ReadAllText(_paths.ConnectionsFile), NetJson.Options);
            foreach (var (name, config) in file?.Connections ?? new Dictionary<string, ConnectionConfig>())
            {
                if (NetworkdFile.ValidInterfaceName(name) && Sanitize(config) is { } ok)
                {
                    result[name] = ok;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    public ConnectionConfig Get(string name) => Load().GetValueOrDefault(name) ?? ConnectionConfig.Automatic;

    public void Set(string name, ConnectionConfig config)
    {
        var all = Load();
        if (config.Mode == ConnectionMode.Automatic)
        {
            all.Remove(name);
        }
        else
        {
            all[name] = config;
        }

        AtomicFile.Write(_paths.ConnectionsFile, JsonSerializer.Serialize(new ConnectionsFile(1, all), NetJson.Options));
    }

    public PendingRecord? LoadPending()
    {
        try
        {
            if (!File.Exists(_paths.PendingFile))
            {
                return null;
            }

            var p = JsonSerializer.Deserialize<PendingRecord>(File.ReadAllText(_paths.PendingFile), NetJson.Options);
            if (p is not null && NetworkdFile.ValidInterfaceName(p.Interface) && Sanitize(p.Previous) is { } prev)
            {
                return p with { Previous = prev };
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    public void SavePending(PendingRecord pending) =>
        AtomicFile.Write(_paths.PendingFile, JsonSerializer.Serialize(pending, NetJson.Options));

    public void ClearPending()
    {
        try
        {
            File.Delete(_paths.PendingFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Hand-edited or damaged entries are re-checked; Automatic entries carry no values.</summary>
    private static ConnectionConfig? Sanitize(ConnectionConfig? config)
    {
        if (config is null)
        {
            return null;
        }

        if (config.Mode == ConnectionMode.Automatic)
        {
            return ConnectionConfig.Automatic;
        }

        var checkedResult = ManualValidator.Validate(new ManualFields(
            config.Address,
            Ipv4.PrefixToMask(config.Prefix),
            config.Gateway,
            config.DnsServers.ElementAtOrDefault(0),
            config.DnsServers.ElementAtOrDefault(1)));
        return checkedResult.Config;
    }
}

public static class AtomicFile
{
    /// <summary>Write, flush to disk, then rename over the target so a power cut never leaves half a file.</summary>
    public static void Write(string path, string text, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = path + ".tmp";
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            UnixCreateMode = mode,
        };
        using (var stream = new FileStream(temp, options))
        {
            using var writer = new StreamWriter(stream);
            writer.Write(text);
            writer.Flush();
            stream.Flush(true);
        }

        File.Move(temp, path, overwrite: true);
    }
}
