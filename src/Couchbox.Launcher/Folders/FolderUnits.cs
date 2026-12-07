using System.Text;

namespace Couchbox.Launcher.Folders;

/// <summary>
/// The systemd units for one folder: an automount that does nothing until something opens the folder,
/// and the mount it starts. Nothing here is ordered before local-fs.target or remote-fs.target, so a
/// NAS that is off can never slow a boot.
/// </summary>
public static class FolderUnits
{
    public const string Group = "couchshare";
    public const int MountTimeoutSeconds = 12;
    public const int JobTimeoutSeconds = 20;
    public const int IdleTimeoutSeconds = 600;

    /// <summary>Same result as <c>systemd-escape --path</c>.</summary>
    public static string EscapePath(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var trimmed = string.Join('/', parts);
        if (trimmed.Length == 0)
        {
            return "-";
        }

        var builder = new StringBuilder();
        var first = true;
        foreach (var b in Encoding.UTF8.GetBytes(trimmed))
        {
            var c = (char)b;
            if (c == '/')
            {
                builder.Append('-');
            }
            else if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ':' or '_'
                     || (c == '.' && !first))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append("\\x").Append(b.ToString("x2"));
            }

            first = false;
        }

        return builder.ToString();
    }

    /// <summary>The unit name for a mount point, such as var-lib-couchbox-shares-unas\x2dmovies.mount.</summary>
    public static string UnitName(string mountPoint, string suffix) => EscapePath(mountPoint) + "." + suffix;

    /// <summary>The user name and password, one per line, for mount.cifs. Never on a command line.</summary>
    public static string CredFileText(string user, string password) =>
        $"username={user}\npassword={password}\n";

    public static string Source(FolderEntry e)
    {
        if (e.Type == FolderTypes.Smb)
        {
            return $"//{e.Server}/{e.Folder}";
        }

        var host = e.Server.Contains(':') ? $"[{e.Server}]" : e.Server;
        return $"{host}:{e.Folder}";
    }

    /// <summary>The file system type to hand to mount for this version.</summary>
    public static string FsType(FolderEntry e) => FsType(e.Type, e.Version);

    public static string FsType(string type, string? version) =>
        type == FolderTypes.Smb ? "cifs" : version == "3" ? "nfs" : "nfs4";

    public static string DefaultVersion(string type) => type == FolderTypes.Smb ? "3.1.1" : "4";

    /// <summary>The next version to try when the first is refused for a protocol reason. Null when nothing is left.</summary>
    public static string? Fallback(string type, string version) => (type, version) switch
    {
        (FolderTypes.Smb, "3.1.1") => "3.0",
        (FolderTypes.Nfs, "4") => "3",
        _ => null,
    };

    /// <summary>The mount options for a folder. credentialsFile is a path, never a password.</summary>
    public static string Options(string type, string access, string? version, string? credentialsFile)
    {
        var rw = access == FolderAccess.ReadWrite;
        var v = version ?? DefaultVersion(type);
        var list = new List<string> { rw ? "rw" : "ro" };
        if (type == FolderTypes.Smb)
        {
            list.Add($"vers={v}");
            if (credentialsFile is not null)
            {
                list.Add($"credentials={credentialsFile}");
            }

            list.Add("uid=root");
            list.Add($"gid={Group}");
            list.Add(rw ? "file_mode=0664" : "file_mode=0444");
            list.Add(rw ? "dir_mode=0775" : "dir_mode=0555");
            list.Add(rw ? "hard" : "soft");
        }
        else
        {
            if (v == "3")
            {
                list.Add("vers=3");
                // No lock helper (rpc.statd) is running or wanted at boot.
                list.Add("nolock");
            }

            if (rw)
            {
                list.Add("hard");
            }
            else
            {
                list.Add("soft");
                list.Add("timeo=50");
                list.Add("retrans=2");
            }
        }

        list.Add("nosuid");
        list.Add("nodev");
        return string.Join(',', list);
    }

    public static string MountUnit(FolderEntry e, FolderPaths paths)
    {
        var where = paths.MountPoint(e.Id);
        var cred = e.Type == FolderTypes.Smb ? paths.CredFile(e.Id) : null;
        var text = new StringBuilder();
        text.Append("# Written by couchbox-mounts-apply. Do not edit.\n");
        text.Append("[Unit]\n");
        text.Append($"Description=Couchbox network folder {e.Id}\n");
        // Not WantedBy anything, not Before local-fs.target or remote-fs.target.
        text.Append("# No network ordering on purpose: the folder is only mounted when it is opened, and a failed\n");
        text.Append("# attempt is retried on the next open. Waiting for \"online\" would stall on an unused Wi-Fi adapter.\n");
        text.Append("DefaultDependencies=no\n");
        text.Append("Conflicts=umount.target\n");
        text.Append("Before=umount.target\n");
        // A program that opens the folder while the NAS is off gets an error, not a long wait.
        text.Append($"JobTimeoutSec={JobTimeoutSeconds}\n");
        text.Append('\n');
        text.Append("[Mount]\n");
        text.Append($"What={Source(e)}\n");
        text.Append($"Where={where}\n");
        text.Append($"Type={FsType(e)}\n");
        text.Append($"Options={Options(e.Type, e.Access, e.Version, cred)}\n");
        text.Append($"TimeoutSec={MountTimeoutSeconds}\n");
        return text.ToString();
    }

    public static string AutomountUnit(FolderEntry e, FolderPaths paths)
    {
        var text = new StringBuilder();
        text.Append("# Written by couchbox-mounts-apply. Do not edit.\n");
        text.Append("[Unit]\n");
        text.Append($"Description=Couchbox network folder {e.Id} (opens when used)\n");
        text.Append("DefaultDependencies=no\n");
        text.Append("Conflicts=umount.target\n");
        text.Append("Before=umount.target\n");
        text.Append('\n');
        text.Append("[Automount]\n");
        text.Append($"Where={paths.MountPoint(e.Id)}\n");
        text.Append("DirectoryMode=0755\n");
        // Let go of an idle connection, so a NAS that restarts never leaves a stuck mount.
        text.Append($"TimeoutIdleSec={IdleTimeoutSeconds}\n");
        return text.ToString();
    }
}
