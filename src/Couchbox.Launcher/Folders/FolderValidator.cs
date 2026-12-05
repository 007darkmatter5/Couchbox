using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Couchbox.Launcher.Folders;

/// <summary>
/// Every check on what the person typed. The page runs it for friendly messages; the root helper
/// runs it again, because the helper never trusts the page.
/// </summary>
public static class FolderValidator
{
    public const int MaxName = 40;
    public const int MaxServer = 253;
    public const int MaxFolder = 200;
    public const int MaxUser = 64;
    public const int MaxPassword = 127;
    public const int MaxFolders = 24;
    public const int MaxId = 24;

    public const string NameKey = "name";
    public const string ServerKey = "server";
    public const string FolderKey = "folder";
    public const string UserKey = "user";
    public const string PasswordKey = "password";

    public static string? CheckName(string? name)
    {
        var text = name?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "Type a name for this folder.";
        }

        if (text.Length > MaxName || HasControl(text))
        {
            return $"Use a shorter name, up to {MaxName} letters.";
        }

        return null;
    }

    /// <summary>A host name, an IPv4 address or an IPv6 address. Nothing else: no ports, paths or spaces.</summary>
    public static string? CheckServer(string? server)
    {
        const string bad = "That doesn't look like a server name or address.";
        var text = Server(server);
        if (text.Length == 0 || text.Length > MaxServer)
        {
            return bad;
        }

        if (text.Contains(':'))
        {
            var ok = text.All(c => Uri.IsHexDigit(c) || c is ':' or '.')
                && IPAddress.TryParse(text, out var address)
                && address.AddressFamily == AddressFamily.InterNetworkV6;
            return ok ? null : bad;
        }

        foreach (var label in text.Split('.'))
        {
            if (label.Length is 0 or > 63
                || label[0] == '-' || label[^1] == '-'
                || !label.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return bad;
            }
        }

        return null;
    }

    /// <summary>The server as it is stored: trimmed, and without the [ ] around an IPv6 address.</summary>
    public static string Server(string? server)
    {
        var text = server?.Trim() ?? string.Empty;
        return text.Length > 2 && text[0] == '[' && text[^1] == ']' ? text[1..^1] : text;
    }

    public static string? CheckFolder(string? type, string? folder)
    {
        var text = Folder(type, folder);
        const string bad = "That folder name can't be used.";
        if (text.Length == 0 || text.Length > MaxFolder || HasControl(text))
        {
            return bad;
        }

        if (text.IndexOfAny(['\\', '%', '"', '\'', '`']) >= 0)
        {
            return bad;
        }

        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is ".." or "."))
        {
            return bad;
        }

        return null;
    }

    /// <summary>The folder as it is stored: SMB has no leading or trailing slash, NFS starts with one.</summary>
    public static string Folder(string? type, string? folder)
    {
        var text = (folder ?? string.Empty).Trim();
        if (type == FolderTypes.Nfs)
        {
            var path = "/" + string.Join('/', text.Split('/', StringSplitOptions.RemoveEmptyEntries));
            return text.Length == 0 ? string.Empty : path;
        }

        return string.Join('/', text.Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string? CheckUser(string? user)
    {
        var text = user ?? string.Empty;
        if (text.Length == 0 || text.Length > MaxUser || HasControl(text) || text != text.Trim())
        {
            return "Type the user name for this server.";
        }

        return null;
    }

    public static string? CheckPassword(string? password)
    {
        var text = password ?? string.Empty;
        if (text.Length == 0 || text.Length > MaxPassword || HasControl(text))
        {
            return "Type the password for this user.";
        }

        return null;
    }

    public static bool ValidVersion(string type, string? version) =>
        version is null
        || (type == FolderTypes.Smb ? version is "3.1.1" or "3.0" : version is "4" or "3");

    /// <summary>Everything a new folder needs, as a field-to-sentence map. Empty when it is all fine.</summary>
    public static Dictionary<string, string> CheckAll(FolderRequest r)
    {
        var errors = new Dictionary<string, string>();
        if (!FolderTypes.Valid(r.Type))
        {
            errors["type"] = "Choose a type of folder.";
            return errors;
        }

        Add(errors, NameKey, CheckName(r.Name));
        Add(errors, ServerKey, CheckServer(r.Server));
        Add(errors, FolderKey, CheckFolder(r.Type, r.Folder));
        if (r.Type == FolderTypes.Smb)
        {
            Add(errors, UserKey, CheckUser(r.User));
            // A guest sign-in (a share found on the network that needs none) has no password.
            if (!(r.User == "guest" && string.IsNullOrEmpty(r.Password)))
            {
                Add(errors, PasswordKey, CheckPassword(r.Password));
            }
        }

        if (!FolderAccess.Valid(r.Access ?? FolderAccess.ReadOnly))
        {
            errors["access"] = "Choose read only or can change files.";
        }

        if (!ValidVersion(r.Type!, r.Version))
        {
            errors["version"] = "Unknown connection type.";
        }

        if (r.UsedFor is { } used && (used.Length > MaxName || HasControl(used)))
        {
            errors["usedFor"] = "That label is too long.";
        }

        return errors;
    }

    /// <summary>Only what a test needs: it never needs a name.</summary>
    public static Dictionary<string, string> CheckForTest(FolderRequest r) =>
        CheckAll(r with { Name = string.IsNullOrWhiteSpace(r.Name) ? "test" : r.Name });

    private static void Add(Dictionary<string, string> errors, string key, string? error)
    {
        if (error is not null)
        {
            errors[key] = error;
        }
    }

    public static bool HasControl(string text) => text.Any(c => char.IsControl(c));

    /// <summary>A short permanent name for a folder, made once from the friendly name: letters, digits and dashes.</summary>
    public static string Slug(string name, IReadOnlyCollection<string> taken)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-' && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > MaxId - 3)
        {
            slug = slug[..(MaxId - 3)].Trim('-');
        }

        if (slug.Length == 0)
        {
            slug = "folder";
        }

        var id = slug;
        for (var n = 2; taken.Contains(id); n++)
        {
            id = $"{slug}-{n}";
        }

        return id;
    }

    /// <summary>True for an id the helper itself could have made. Used before an id touches a path.</summary>
    public static bool ValidId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= MaxId
        && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
        && id[0] != '-' && id[^1] != '-';
}
