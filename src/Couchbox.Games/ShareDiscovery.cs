using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;

namespace Couchbox.Games;

/// <summary>
/// Finds SMB servers on the LAN and lists their shares. mDNS first, then
/// NetBIOS and a short WS-Discovery probe. Nothing here is a saved list.
/// </summary>
public static class ShareDiscovery
{
    public static IReadOnlyList<FoundServer> Find()
    {
        var found = new List<FoundServer>();
        AddAvahi(Run("avahi-browse", ["-tprk", "_smb._tcp"], 5000).Text, found);
        var broadcast = Run("nmblookup", ["*"], 4000).Text;
        AddNetBios(broadcast, found);
        foreach (var address in BroadcastAddresses(broadcast))
        {
            AddNmbStatus(address, Run("nmblookup", ["-A", address], 3000).Text, found);
        }

        AddWs(Probe(TimeSpan.FromSeconds(2)), found);
        return found;
    }

    public static FoundShares ListShares(string host, bool guest, string? user, string? password)
    {
        if (!SafeHost(host))
        {
            return new FoundShares(false, [], "That share didn't open. Check the name and password.");
        }

        var (code, text) = Smb(["-g", "-L", "//" + host], guest, user, password, 8000);
        return ParseListing(text, code);
    }

    public static FoundFolders ListFolders(string host, string share, string? relative, bool guest, string? user, string? password)
    {
        if (!SafeHost(host) || !SafeName(share) || !SafeRelative(relative))
        {
            return new FoundFolders([], "That share didn't open. Check the name and password.");
        }

        var command = string.IsNullOrEmpty(relative) ? "ls" : "cd \"" + relative.Replace("\"", "", StringComparison.Ordinal) + "\"; ls";
        var (code, text) = Smb(["//" + host + "/" + share, "-c", command], guest, user, password, 8000);
        if (Denied(text))
        {
            return new FoundFolders([], "That share didn't open. Check the name and password.");
        }

        return new FoundFolders(ParseFolders(text), code == 0 || ParseFolders(text).Count > 0 ? "" : "That share didn't open. Check the name and password.");
    }

    public static bool CanOpen(string host, string share, string? relative, bool guest, string? user, string? password)
    {
        var folders = ListFolders(host, share, relative, guest, user, password);
        return folders.Error.Length == 0;
    }

    public static IReadOnlyList<FoundServer> ParseAvahi(string text)
    {
        var found = new List<FoundServer>();
        AddAvahi(text, found);
        return found;
    }

    public static IReadOnlyList<FoundServer> ParseNetBios(string text)
    {
        var found = new List<FoundServer>();
        AddNetBios(text, found);
        return found;
    }

    public static FoundShares ParseListing(string text, int exitCode)
    {
        if (Denied(text))
        {
            return new FoundShares(true, [], "");
        }

        var names = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Disk|", StringComparison.Ordinal))
            {
                var name = line.Split('|')[1].Trim();
                if (SafeName(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }

        if (names.Count == 0 && exitCode != 0)
        {
            return new FoundShares(false, [], "That share didn't open. Check the name and password.");
        }

        return new FoundShares(false, names, "");
    }

    public static IReadOnlyList<string> ParseFolders(string text)
    {
        var names = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var match = Regex.Match(raw, @"^\s*(.+?)\s+([DHSARN]+)\s+\d+\s");
            if (!match.Success || !match.Groups[2].Value.Contains('D'))
            {
                continue;
            }

            var name = match.Groups[1].Value.Trim();
            if (name is "." or ".." || !SafeName(name) || names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            names.Add(name);
        }

        return names;
    }

    private static void AddAvahi(string text, List<FoundServer> found)
    {
        foreach (var raw in text.Split('\n'))
        {
            if (!raw.StartsWith('='))
            {
                continue;
            }

            var parts = raw.Split(';');
            if (parts.Length < 8)
            {
                continue;
            }

            var iface = parts[1];
            if (iface.Equals("lo", StringComparison.OrdinalIgnoreCase) || iface.StartsWith("docker", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Unescape(parts[3]).Trim();
            var host = parts[6].Trim().TrimEnd('.');
            var address = parts[7].Trim();
            if (address.Contains(':'))
            {
                continue;
            }

            var where = address.Length > 0 && SafeHost(address) ? address : host;
            if (name.Length == 0 || !SafeHost(where))
            {
                continue;
            }

            Add(found, name, where);
        }
    }

    private static IEnumerable<string> BroadcastAddresses(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var cut = line.IndexOf(' ');
            if (cut <= 0)
            {
                continue;
            }

            var address = line[..cut].Trim();
            if (SafeHost(address) && address.Contains('.') && seen.Add(address))
            {
                yield return address;
            }
        }
    }

    private static void AddNmbStatus(string address, string text, List<FoundServer> found)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var mark = line.IndexOf("<20>", StringComparison.Ordinal);
            if (mark <= 0 || line.Contains("<GROUP>", StringComparison.Ordinal))
            {
                continue;
            }

            var name = line[..mark].Trim();
            if (name.Length == 0 || name.StartsWith("__", StringComparison.Ordinal) || name.StartsWith("..", StringComparison.Ordinal))
            {
                continue;
            }

            Add(found, name, address);
        }
    }

    private static void AddNetBios(string text, List<FoundServer> found)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var cut = line.IndexOf(' ');
            if (cut <= 0)
            {
                continue;
            }

            var address = line[..cut].Trim();
            var rest = line[(cut + 1)..].Trim();
            if (!rest.EndsWith("<20>", StringComparison.Ordinal) || !SafeHost(address))
            {
                continue;
            }

            var name = rest[..^4].Trim();
            if (name.Length == 0 || name.StartsWith("__", StringComparison.Ordinal))
            {
                continue;
            }

            Add(found, name, address);
        }
    }

    private static void AddWs(string text, List<FoundServer> found)
    {
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            var doc = new XmlDocument();
            doc.LoadXml(text);
            var addresses = doc.GetElementsByTagName("XAddrs");
            var scopes = doc.GetElementsByTagName("Scopes");
            var name = scopes.Count > 0 ? scopes[0]?.InnerText ?? "" : "";
            var host = "";
            if (addresses.Count > 0)
            {
                var addr = addresses[0]?.InnerText ?? "";
                if (Uri.TryCreate(addr.Split(' ')[0], UriKind.Absolute, out var uri))
                {
                    host = uri.Host;
                }
            }

            if (SafeHost(host))
            {
                Add(found, name.Length == 0 ? host : name, host);
            }
        }
        catch (XmlException)
        {
        }
    }

    private static void Add(List<FoundServer> found, string name, string host)
    {
        if (found.Any(item => item.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        found.Add(new FoundServer(name, host));
    }

    private static (int Code, string Text) Smb(IReadOnlyList<string> args, bool guest, string? user, string? password, int timeoutMs)
    {
        string? auth = null;
        try
        {
            var all = new List<string>();
            if (guest)
            {
                all.Add("-N");
            }
            else
            {
                auth = Path.Combine(Path.GetTempPath(), "couchbox-auth-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(auth, AuthFile(user, password));
                if (OperatingSystem.IsLinux())
                {
                    try
                    {
                        File.SetUnixFileMode(auth, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                all.Add("-A");
                all.Add(auth);
            }

            all.AddRange(args);
            return Run("smbclient", all, timeoutMs);
        }
        finally
        {
            if (auth is not null)
            {
                try
                {
                    File.Delete(auth);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static (int Code, string Text) Run(string file, IReadOnlyList<string> args, int timeoutMs)
    {
        try
        {
            var start = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return (1, "");
            }

            // Read on the thread pool. Waiting on the UI context deadlocks once the
            // process closes the pipes and the read tries to resume there.
            var stdout = Task.Run(process.StandardOutput.ReadToEnd);
            var stderr = Task.Run(process.StandardError.ReadToEnd);
            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                return (1, "");
            }

            if (!stdout.Wait(2000) || !stderr.Wait(2000))
            {
                return (process.ExitCode, "");
            }

            return (process.ExitCode, stdout.Result + "\n" + stderr.Result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return (1, "");
        }
    }

    private static string Probe(TimeSpan wait)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            socket.ReceiveTimeout = (int)wait.TotalMilliseconds;
            var id = Guid.NewGuid();
            var body = """
                <?xml version="1.0" encoding="utf-8"?>
                <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope" xmlns:wsa="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:wsd="http://schemas.xmlsoap.org/ws/2005/04/discovery">
                <soap:Header>
                <wsa:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</wsa:Action>
                <wsa:MessageID>urn:uuid:
                """ + id + """
                </wsa:MessageID>
                <wsa:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</wsa:To>
                </soap:Header>
                <soap:Body><wsd:Probe/></soap:Body>
                </soap:Envelope>
                """;
            var bytes = Encoding.UTF8.GetBytes(body);
            socket.SendTo(bytes, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702));
            var buffer = new byte[8192];
            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            var read = socket.ReceiveFrom(buffer, ref remote);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or ArgumentException)
        {
            return "";
        }
    }

    public static string AuthFile(string? user, string? password)
    {
        var (name, domain) = ShareMount.SplitLogin(user ?? "");
        var text = "username = " + OneLine(name) + "\npassword = " + OneLine(password ?? "") + "\n";
        if (!string.IsNullOrEmpty(domain))
        {
            text += "domain = " + OneLine(domain) + "\n";
        }

        return text;
    }

    private static string OneLine(string value) => value.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

    private static bool Denied(string text) =>
        text.Contains("NT_STATUS_ACCESS_DENIED", StringComparison.Ordinal)
        || text.Contains("NT_STATUS_LOGON_FAILURE", StringComparison.Ordinal)
        || text.Contains("NT_STATUS_NO_LOGON_SERVERS", StringComparison.Ordinal);

    private static string Unescape(string text)
    {
        var built = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 3 < text.Length && text.Skip(i + 1).Take(3).All(char.IsDigit))
            {
                built.Append((char)int.Parse(text.Substring(i + 1, 3)));
                i += 3;
            }
            else
            {
                built.Append(text[i]);
            }
        }

        return built.ToString();
    }

    private static bool SafeHost(string value) =>
        value.Length is > 0 and <= 80
        && value.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
        && !value.Contains("..", StringComparison.Ordinal);

    private static bool SafeName(string value) =>
        value.Length is > 0 and <= 80
        && value.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
        && !value.Equals("IPC$", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("print$", StringComparison.OrdinalIgnoreCase);

    private static bool SafeRelative(string? value) =>
        string.IsNullOrEmpty(value)
        || (value.Length <= 160
            && !value.Contains("..", StringComparison.Ordinal)
            && value.Split('/', StringSplitOptions.RemoveEmptyEntries).All(SafeName));
}

public sealed record FoundServer(string Name, string Host);

public sealed record FoundShares(bool NeedsCredentials, IReadOnlyList<string> Names, string Error);

public sealed record FoundFolders(IReadOnlyList<string> Names, string Error);
