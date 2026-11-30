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

        var cred = guest
            ? "username=guest\npassword=\n"
            : "username=" + (username ?? "") + "\npassword=" + (password ?? "") + "\n";
        File.WriteAllText(credentialsPath, cred);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                File.SetUnixFileMode(credentialsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var options = guest
            ? "guest,vers=3.0,soft,timeo=5,retrans=1,noserverino,ro,file_mode=0444,dir_mode=0555,_netdev,x-systemd.mount-timeout=10s,x-systemd.idle-timeout=120"
            : "credentials=" + credentialsPath + ",vers=3.0,soft,timeo=5,retrans=1,noserverino,ro,file_mode=0444,dir_mode=0555,_netdev,x-systemd.mount-timeout=10s,x-systemd.idle-timeout=120";
        File.WriteAllText(Path.Combine(mountsDirectory, "games.mount"),
            "[Mount]\nWhat=" + unc + "\nWhere=" + MountPoint + "\nType=cifs\nOptions=" + options + "\n");
        File.WriteAllText(Path.Combine(mountsDirectory, "games.automount"),
            "[Automount]\nWhere=" + MountPoint + "\nTimeoutIdleSec=120\n\n[Install]\nWantedBy=multi-user.target\n");
    }

    public static bool IsUnc(string unc) => TrySplit(unc, out _, out _);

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
