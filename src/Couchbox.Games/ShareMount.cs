namespace Couchbox.Games;

/// <summary>
/// Writes the Games SMB mount under /var. The password stays in the credentials
/// file. The unit only points at that file. A root helper installs it.
/// </summary>
public static class ShareMount
{
    public const string MountPoint = "/srv/shares/games";

    public static void Write(string mountsDirectory, string credentialsPath, string unc, bool guest, string? username, string? password)
    {
        if (!IsUnc(unc))
        {
            throw new InvalidDataException("Share path");
        }

        Directory.CreateDirectory(mountsDirectory);
        var credDir = Path.GetDirectoryName(credentialsPath);
        if (!string.IsNullOrEmpty(credDir))
        {
            Directory.CreateDirectory(credDir);
        }

        WriteCredentials(credentialsPath, CredentialText(guest, username, password));

        var options = guest
            ? "guest,vers=3.0,soft,retrans=1,noserverino,ro,file_mode=0444,dir_mode=0555,_netdev,x-systemd.mount-timeout=10s,x-systemd.idle-timeout=120"
            : "credentials=" + credentialsPath + ",vers=3.0,soft,retrans=1,noserverino,ro,file_mode=0444,dir_mode=0555,_netdev,x-systemd.mount-timeout=10s,x-systemd.idle-timeout=120";
        DurableFile.Write(Path.Combine(mountsDirectory, "games.mount"),
            "[Mount]\nWhat=" + unc + "\nWhere=" + MountPoint + "\nType=cifs\nOptions=" + options + "\n");
        DurableFile.Write(Path.Combine(mountsDirectory, "games.automount"),
            "[Automount]\nWhere=" + MountPoint + "\nTimeoutIdleSec=120\n\n[Install]\nWantedBy=multi-user.target\n");
    }

    public static bool IsUnc(string unc) => TrySplit(unc, out _, out _);

    /// <summary>
    /// mount.cifs credentials. A name like WORKGROUP\user or user@workgroup
    /// is stored as username plus domain. The password is one line, unchanged.
    /// </summary>
    public static string CredentialText(bool guest, string? username, string? password)
    {
        if (guest)
        {
            return "username=guest\npassword=\n";
        }

        var (name, domain) = SplitLogin(username ?? "");
        var text = "username=" + OneLine(name) + "\npassword=" + OneLine(password ?? "") + "\n";
        if (!string.IsNullOrEmpty(domain))
        {
            text += "domain=" + OneLine(domain) + "\n";
        }

        return text;
    }

    public static (string Name, string? Domain) SplitLogin(string username)
    {
        var slash = username.IndexOf('\\');
        if (slash > 0 && slash < username.Length - 1)
        {
            return (username[(slash + 1)..], username[..slash]);
        }

        var at = username.LastIndexOf('@');
        if (at > 0 && at < username.Length - 1)
        {
            return (username[..at], username[(at + 1)..]);
        }

        return (username, null);
    }

    private static string OneLine(string value) => value.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

    /// <summary>
    /// The helper locks the credential file to root. A later change cannot
    /// replace that file, so the new text lands in a sibling the helper installs.
    /// </summary>
    public static void WriteCredentials(string credentialsPath, string cred)
    {
        if (TryWrite(credentialsPath, cred))
        {
            return;
        }

        if (!TryWrite(credentialsPath + ".next", cred))
        {
            throw new IOException("Share credentials");
        }
    }

    private static bool TryWrite(string path, string cred)
    {
        try
        {
            // A root-owned credential file cannot be replaced by the launcher.
            // The new text then goes to the sibling the helper installs.
            if (File.Exists(path))
            {
                using var probe = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            }

            DurableFile.Write(path, cred, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when <paramref name="mountPoint"/> is a mount in a /proc/self/mountinfo dump.
    /// An empty directory at that path is not a mounted share.
    /// </summary>
    public static bool IsMounted(string mountPoint, string mountInfo)
    {
        foreach (var raw in mountInfo.Split('\n'))
        {
            var parts = raw.Split(' ');
            if (parts.Length > 4 && parts[4] == mountPoint)
            {
                return true;
            }
        }

        return false;
    }

    public static bool TrySplit(string unc, out string share, out string relative)
    {
        share = "";
        relative = "";
        if (string.IsNullOrWhiteSpace(unc) || unc.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var text = unc.Trim().Replace('\\', '/');
        if (!text.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Any(part => part is "." or ".." || part.Contains(' ')))
        {
            return false;
        }

        if (!parts.All(part => part.Length <= 80 && part.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')))
        {
            return false;
        }

        share = "//" + parts[0] + "/" + parts[1];
        relative = string.Join('/', parts.Skip(2));
        return true;
    }
}

/// <summary>
/// What Settings may show about the share login. The password stays in the
/// credential file. This text is only guest or user.
/// </summary>
public static class ShareStatus
{
    public const string Guest = "guest";

    public const string User = "user";

    public static string PathFor(string credentialsPath) => credentialsPath + ".status";

    public static string Format(bool guest) => guest ? Guest : User;

    public static (bool Known, bool Guest, bool User) Read(string text)
    {
        var line = text.Replace("\r", "").Split('\n')[0].Trim();
        if (line == Guest)
        {
            return (true, true, false);
        }

        if (line == User)
        {
            return (true, false, true);
        }

        return (false, false, false);
    }
}
