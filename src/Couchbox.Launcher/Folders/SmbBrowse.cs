using System.Text.RegularExpressions;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

public enum BrowseKind
{
    Listed,

    /// <summary>The server refused: the sign-in is wrong or may not look in this folder.</summary>
    NotAllowed,

    /// <summary>Signed in fine, but the server will not let this user look in this folder.</summary>
    AccessDenied,

    /// <summary>The share or the folder is not there (any more).</summary>
    NotFound,

    TimedOut,

    /// <summary>No answer, refused, or nothing usable came back.</summary>
    Failed,
}

public sealed record BrowseOutcome(BrowseKind Kind, string[] Dirs, bool More);

/// <summary>
/// Looking inside a share: what <c>smbclient //server/share -c 'ls "a/b/*"'</c> prints, which of it is a folder
/// worth showing, and what it says when it fails. The same code serves the TV and the computer pages.
/// </summary>
public static partial class SmbBrowse
{
    public const int MaxListed = 500;
    public const int MaxDepth = 12;

    public const string EmptyText = "There are no folders inside this one.";
    public const string NotAllowedText = "You're not allowed to open this folder.";
    public const string AccessDeniedText = "This user isn't allowed to open that folder. Check this user's permissions on the NAS.";
    public const string NotFoundText = "That folder isn't there any more.";
    public const string FailedText = "Couldn't look inside that folder.";
    public const string BadPathText = "That folder can't be opened.";

    // "  name ... <attributes> <size>  <date>": the name is padded to 30 characters or runs on, the attributes are right
    // aligned in 7, then the size and a ctime-style date. Read from the right, so a name may hold spaces and digits.
    [GeneratedRegex(
        @"^  (?<name>.*)\s+(?<attr>[A-Za-z]+)\s+(?<size>\d+)\s+(?<date>[A-Za-z]{3}\s+[A-Za-z]{3}\s+\d{1,2}\s+\d{1,2}:\d{2}:\d{2}\s+\d{4}|\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}\S*)\s*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex EntryLine();

    [GeneratedRegex(@"blocks of size \d+", RegexOptions.CultureInvariant)]
    private static partial Regex Footer();

    /// <summary>
    /// True for a name that can be shown, opened and saved: nothing the folder checks refuse, and none of the
    /// characters smbclient's command line would treat as more than a name (; " and wildcards).
    /// </summary>
    public static bool ValidSegment(string? name) =>
        !string.IsNullOrEmpty(name)
        && name.Length <= FolderValidator.MaxFolder
        && name is not ("." or "..")
        && name.IndexOfAny(['/', ';', '*', '?', '<', '>', '|', ':']) < 0
        && FolderValidator.CheckFolder(FolderTypes.Smb, name) is null;

    /// <summary>The share and the folders below it as separate names, or false if any of it can't be used.</summary>
    public static bool TryParse(string? share, string? path, out string[] parts)
    {
        parts = [];
        if (!ValidSegment(share))
        {
            return false;
        }

        var list = new List<string>();
        if (!string.IsNullOrEmpty(path))
        {
            if (path[0] == '/')
            {
                return false;
            }

            foreach (var part in path.Split('/'))
            {
                if (!ValidSegment(part))
                {
                    return false;
                }

                list.Add(part);
            }
        }

        if (list.Count > MaxDepth || share!.Length + list.Sum(p => p.Length + 1) + 1 > FolderValidator.MaxFolder)
        {
            return false;
        }

        parts = list.ToArray();
        return true;
    }

    /// <summary>The folder as the add form stores it: <c>Media/Games</c>, or just <c>Media</c> at the top of a share.</summary>
    public static string FolderPath(string share, IEnumerable<string> below) =>
        string.Join('/', new[] { share }.Concat(below));

    /// <summary>The title of a browse screen: <c>Media &gt; Games</c>.</summary>
    public static string Title(string share, IEnumerable<string> below) =>
        string.Join(" > ", new[] { share }.Concat(below));

    /// <summary>The folders in what smbclient printed: directories only, no ., .., hidden, system or $ names, sorted, capped.</summary>
    public static (string[] Dirs, bool More, bool SawListing) Parse(string output)
    {
        var dirs = new List<string>();
        var saw = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (Footer().IsMatch(line))
            {
                saw = true;
                continue;
            }

            var m = EntryLine().Match(line);
            if (!m.Success)
            {
                continue;
            }

            saw = true;
            var name = m.Groups["name"].Value.TrimEnd();
            var attr = m.Groups["attr"].Value;
            if (!attr.Contains('D') || attr.Contains('H') || attr.Contains('S')
                || name.EndsWith('$') || !ValidSegment(name) || dirs.Contains(name))
            {
                continue;
            }

            dirs.Add(name);
        }

        dirs.Sort((a, b) =>
        {
            var c = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a, b);
        });
        var more = dirs.Count > MaxListed;
        return (more ? dirs.Take(MaxListed).ToArray() : dirs.ToArray(), more, saw);
    }

    /// <summary>Sorts a finished smbclient run into a listing or one of the ways it fails.</summary>
    public static BrowseOutcome Classify(CommandResult result, bool signedIn = false)
    {
        if (result.ExitCode == 124)
        {
            return new BrowseOutcome(BrowseKind.TimedOut, [], false);
        }

        var (dirs, more, saw) = Parse(result.Output);
        if (saw)
        {
            return new BrowseOutcome(BrowseKind.Listed, dirs, more);
        }

        var text = (result.Output + "\n" + result.Error).ToUpperInvariant();
        if (Has(text, "NT_STATUS_IO_TIMEOUT", "NT_STATUS_CONNECTION_TIMEOUT"))
        {
            return new BrowseOutcome(BrowseKind.TimedOut, [], false);
        }

        if (Has(text, "NT_STATUS_LOGON_FAILURE", "NT_STATUS_WRONG_PASSWORD", "NT_STATUS_ACCOUNT_",
                "NT_STATUS_PASSWORD_", "NT_STATUS_NO_SUCH_USER", "NT_STATUS_LOGON_TYPE_NOT_GRANTED", "NT_STATUS_NO_LOGON_SERVERS",
                "NT_STATUS_SHARING_VIOLATION"))
        {
            return new BrowseOutcome(BrowseKind.NotAllowed, [], false);
        }

        if (Has(text, "NT_STATUS_ACCESS_DENIED"))
        {
            return new BrowseOutcome(signedIn ? BrowseKind.AccessDenied : BrowseKind.NotAllowed, [], false);
        }

        if (Has(text, "NT_STATUS_OBJECT_NAME_NOT_FOUND", "NT_STATUS_OBJECT_PATH_NOT_FOUND", "NT_STATUS_BAD_NETWORK_NAME",
                "NT_STATUS_NO_SUCH_FILE", "NT_STATUS_NOT_A_DIRECTORY", "NT_STATUS_OBJECT_PATH_INVALID"))
        {
            return new BrowseOutcome(BrowseKind.NotFound, [], false);
        }

        // Nothing at all and a clean exit: a folder with nothing in it (some servers leave out . and ..).
        return result.ExitCode == 0 && !text.Contains("NT_STATUS_", StringComparison.Ordinal)
            ? new BrowseOutcome(BrowseKind.Listed, [], false)
            : new BrowseOutcome(BrowseKind.Failed, [], false);
    }

    /// <summary>
    /// The smbclient arguments: no password in them, ever (it is in the auth file). The command is one <c>ls</c> of a
    /// quoted mask, so a failed cd can never fall through to listing the top of the share. Names reach it only after
    /// <see cref="TryParse"/>, which rules out quotes, semicolons and wildcards.
    /// </summary>
    public static string[] Arguments(string host, string share, IReadOnlyList<string> below, string? authFile)
    {
        var args = new List<string> { $"//{host}/{share}", "-m", "SMB3" };
        if (authFile is null)
        {
            args.Add("-N");
        }
        else
        {
            args.Add("-A");
            args.Add(authFile);
        }

        args.Add("-c");
        args.Add(below.Count == 0 ? "ls" : $"ls \"{string.Join('/', below)}/*\"");
        return args.ToArray();
    }

    private static bool Has(string text, params string[] needles) => needles.Any(text.Contains);
}
