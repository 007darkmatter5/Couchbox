using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Network;

/// <summary>Writes the systemd-networkd file for a connection that is set to Manual.</summary>
public static partial class NetworkdFile
{
    public const string FilePrefix = "10-couchbox-";

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,15}$")]
    private static partial Regex InterfaceName();

    public static bool ValidInterfaceName(string? name) =>
        name is not null && InterfaceName().IsMatch(name) && name is not "." and not "..";

    public static string FileName(string interfaceName) => $"{FilePrefix}{interfaceName}.network";

    /// <summary>Null for Automatic: the shipped default file for that kind of connection applies.</summary>
    public static string? Generate(string interfaceName, ConnectionConfig config)
    {
        if (!ValidInterfaceName(interfaceName))
        {
            throw new ArgumentException("bad interface name", nameof(interfaceName));
        }

        if (config.Mode != ConnectionMode.Manual)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("# Written by Couchbox from Settings > Network. Changes here are overwritten.\n");
        sb.Append("[Match]\n");
        sb.Append("Name=").Append(interfaceName).Append('\n');
        sb.Append("\n[Network]\n");
        sb.Append("DHCP=no\n");
        sb.Append("IPv6AcceptRA=yes\n");
        sb.Append("MulticastDNS=yes\n");
        sb.Append("Address=").Append(config.Address).Append('/').Append(config.Prefix).Append('\n');
        sb.Append("Gateway=").Append(config.Gateway).Append('\n');
        foreach (var dns in config.DnsServers)
        {
            sb.Append("DNS=").Append(dns).Append('\n');
        }

        return sb.ToString();
    }
}
