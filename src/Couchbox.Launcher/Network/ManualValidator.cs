namespace Couchbox.Launcher.Network;

public sealed record ManualFields(string? Address, string? Mask, string? Gateway, string? Dns1, string? Dns2);

public sealed record ManualResult(ConnectionConfig? Config, Dictionary<string, string> Errors)
{
    public bool Ok => Config is not null;
}

/// <summary>
/// Checks the Manual settings form. Runs in the launcher so the person sees the problem
/// next to the field, and again in the privileged service, which trusts nothing.
/// </summary>
public static class ManualValidator
{
    public const string Address = "address";
    public const string Mask = "mask";
    public const string Gateway = "gateway";
    public const string Dns1 = "dns1";
    public const string Dns2 = "dns2";

    public static ManualResult Validate(ManualFields f)
    {
        var errors = new Dictionary<string, string>();
        var address = f.Address?.Trim() ?? string.Empty;
        var mask = f.Mask?.Trim() ?? string.Empty;
        var gateway = f.Gateway?.Trim() ?? string.Empty;
        var dns1 = f.Dns1?.Trim() ?? string.Empty;
        var dns2 = f.Dns2?.Trim() ?? string.Empty;

        uint ip = 0, gw = 0;
        var prefix = 0;

        var ipOk = false;
        if (address.Length == 0)
        {
            errors[Address] = "Enter an IP address, like 192.168.1.50.";
        }
        else if (!Ipv4.TryParse(address, out ip) || !Ipv4.IsUnicast(ip))
        {
            errors[Address] = "That isn't a valid IP address. Use four numbers separated by dots, like 192.168.1.50.";
        }
        else
        {
            ipOk = true;
        }

        var maskOk = false;
        if (mask.Length == 0)
        {
            errors[Mask] = "Enter a subnet mask. A common one is 255.255.255.0.";
        }
        else if (!Ipv4.TryMaskToPrefix(mask, out prefix))
        {
            errors[Mask] = "That isn't a valid subnet mask. A common one is 255.255.255.0.";
        }
        else
        {
            maskOk = true;
        }

        if (ipOk && maskOk && (ip == Ipv4.Network(ip, prefix) || ip == Ipv4.Broadcast(ip, prefix)))
        {
            errors[Address] = "That address is reserved for the network itself. Pick a different one.";
            ipOk = false;
        }

        var gwOk = false;
        if (gateway.Length == 0)
        {
            errors[Gateway] = "Enter the gateway, usually your router, like 192.168.1.1.";
        }
        else if (!Ipv4.TryParse(gateway, out gw) || !Ipv4.IsUnicast(gw))
        {
            errors[Gateway] = "That isn't a valid gateway address. Use four numbers separated by dots, like 192.168.1.1.";
        }
        else
        {
            gwOk = true;
        }

        if (gwOk && maskOk)
        {
            if (ipOk && gw == ip)
            {
                errors[Gateway] = "The gateway can't be the same as this Couchbox's IP address.";
            }
            else if (ipOk && !Ipv4.SameSubnet(ip, gw, prefix))
            {
                errors[Gateway] = "The gateway has to be on the same network as the IP address.";
            }
            else if (gw == Ipv4.Network(gw, prefix) || gw == Ipv4.Broadcast(gw, prefix))
            {
                errors[Gateway] = "That address is reserved for the network itself. Pick a different one.";
            }
        }

        var dns = new List<string>();
        if (dns1.Length == 0)
        {
            errors[Dns1] = "Enter a DNS server, like 1.1.1.1.";
        }
        else if (!ValidDns(dns1))
        {
            errors[Dns1] = "That isn't a valid DNS server address. Use four numbers separated by dots, like 1.1.1.1.";
        }
        else
        {
            dns.Add(dns1);
        }

        if (dns2.Length > 0)
        {
            if (!ValidDns(dns2))
            {
                errors[Dns2] = "That isn't a valid DNS server address. Leave it empty if you don't need a second one.";
            }
            else if (dns2 != dns1)
            {
                dns.Add(dns2);
            }
        }

        if (errors.Count > 0)
        {
            return new ManualResult(null, errors);
        }

        return new ManualResult(
            new ConnectionConfig(ConnectionMode.Manual, address, prefix, gateway, dns.ToArray()),
            errors);
    }

    private static bool ValidDns(string text) => Ipv4.TryParse(text, out var v) && Ipv4.IsUnicast(v);
}
