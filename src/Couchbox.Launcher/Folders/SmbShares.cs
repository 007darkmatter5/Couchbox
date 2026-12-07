using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

public enum ShareOutcome
{
    Listed,

    /// <summary>The server wants a user name and password (or the ones given were refused).</summary>
    SignInNeeded,

    /// <summary>Signed in fine, but the server will not list or open this for that user.</summary>
    AccessDenied,

    /// <summary>No answer, refused, or nothing usable came back.</summary>
    Unreachable,
}

/// <summary>Reads what <c>smbclient -L -g</c> prints, and what it says when it fails.</summary>
public static class SmbShares
{
    public const string SmbClient = "/usr/bin/smbclient";

    /// <summary>The Disk shares, in order, without the admin shares (names ending in $). Printers, IPC and comments are dropped.</summary>
    public static string[] Parse(string output)
    {
        var shares = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var parts = line.Split('|');
            if (parts.Length < 2 || parts[0] != "Disk")
            {
                continue;
            }

            var name = parts[1];
            if (name.Length == 0 || name.EndsWith('$') || name.Length > FolderValidator.MaxFolder
                || FolderValidator.CheckFolder(FolderTypes.Smb, name) is not null
                || shares.Contains(name))
            {
                continue;
            }

            shares.Add(name);
        }

        return shares.ToArray();
    }

    /// <summary>Sorts a finished smbclient run into listed, sign-in needed or unreachable.</summary>
    public static ShareOutcome Classify(CommandResult result, bool signedIn)
    {
        var text = (result.Output + "\n" + result.Error).ToUpperInvariant();
        if (result.ExitCode == 0)
        {
            // A server that shows nothing to an anonymous visitor is asking for a sign-in.
            return Parse(result.Output).Length > 0 || signedIn ? ShareOutcome.Listed : ShareOutcome.SignInNeeded;
        }

        if (result.ExitCode == 124)
        {
            return ShareOutcome.Unreachable;
        }

        string[] login =
        [
            "NT_STATUS_LOGON_FAILURE", "NT_STATUS_WRONG_PASSWORD",
            "NT_STATUS_ACCOUNT_", "NT_STATUS_PASSWORD_", "NT_STATUS_NO_SUCH_USER", "NT_STATUS_LOGON_TYPE_NOT_GRANTED",
            "NT_STATUS_NO_LOGON_SERVERS",
        ];
        if (login.Any(text.Contains))
        {
            return ShareOutcome.SignInNeeded;
        }

        // Access denied after a sign-in: the user is known, it just may not look. Without a sign-in it
        // is the server asking for one.
        if (text.Contains("NT_STATUS_ACCESS_DENIED", StringComparison.Ordinal))
        {
            return signedIn ? ShareOutcome.AccessDenied : ShareOutcome.SignInNeeded;
        }

        return ShareOutcome.Unreachable;
    }

    /// <summary>The argument list: no password in it, ever. The sign-in is in a file only root can read.</summary>
    public static string[] Arguments(string host, string? authFile)
    {
        var args = new List<string> { "-L", "//" + host, "-g", "-m", "SMB3" };
        if (authFile is null)
        {
            args.Add("-N");
        }
        else
        {
            args.Add("-A");
            args.Add(authFile);
        }

        return args.ToArray();
    }

    /// <summary>The auth file's text for smbclient -A.</summary>
    public static string AuthFileText(string user, string password) =>
        $"username = {user}\npassword = {password}\n";
}
