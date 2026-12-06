using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

/// <summary>Turns what mount printed (or how it ended) into one of the five plain failure codes.</summary>
public static class FolderErrors
{
    /// <summary>The code for a failed mount. type decides what "access denied" means.</summary>
    public static string Classify(string type, CommandResult result)
    {
        if (result.ExitCode == 124)
        {
            return FolderCodes.Timeout;
        }

        return Classify(type, result.Error + "\n" + result.Output);
    }

    public static string Classify(string type, string text)
    {
        var t = text.ToLowerInvariant();

        // The protocol itself: the server only speaks something we refuse or don't have.
        if (Has(t, "dialect", "protocol not supported", "version or transport protocol is not supported",
                "operation not supported", "mount error(95)", "mount error(93)", "protocol family not supported",
                "invalid argument", "mount error(22)"))
        {
            return FolderCodes.TooNew;
        }

        if (Has(t, "timed out", "timeout", "connection timed out", "mount error(110)", "mount error(11)"))
        {
            return FolderCodes.Timeout;
        }

        if (type == FolderTypes.Smb && Has(t, "permission denied", "mount error(13)", "status_logon_failure",
                "logon failure", "mount error(126)", "required key not available", "status_access_denied",
                "status_account", "status_wrong_password"))
        {
            return FolderCodes.WrongPassword;
        }

        // NFS has no sign-in: being turned away means the folder is not offered to this box.
        if (type == FolderTypes.Nfs && Has(t, "access denied", "permission denied", "mount error(13)"))
        {
            return FolderCodes.NoFolder;
        }

        if (Has(t, "no such file or directory", "mount error(2)", "status_bad_network_name",
                "no such device or address", "does not exist", "not exported", "stale file handle"))
        {
            return FolderCodes.NoFolder;
        }

        if (Has(t, "name or service not known", "temporary failure in name resolution", "could not resolve",
                "unable to find suitable address", "no route to host", "network is unreachable", "host is down",
                "mount error(113)", "mount error(112)", "mount error(101)", "connection refused", "mount error(111)",
                "failed to resolve", "unknown host", "name resolution"))
        {
            return FolderCodes.NotFound;
        }

        // Anything unexpected: the closest plain sentence.
        return FolderCodes.NotFound;
    }

    /// <summary>True when this failure is only about the protocol version, so the next version is worth a try.</summary>
    public static bool IsVersionProblem(string code) => code == FolderCodes.TooNew;

    /// <summary>A failed mount unit's log says the sign-in was refused.</summary>
    public static bool LooksLikeLoginError(string text) =>
        Classify(FolderTypes.Smb, text) == FolderCodes.WrongPassword;

    private static bool Has(string text, params string[] needles) => needles.Any(text.Contains);
}
