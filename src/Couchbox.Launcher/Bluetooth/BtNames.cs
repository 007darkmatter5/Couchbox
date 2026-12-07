using System.Text;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>Names people see: real names stay, bare addresses become a plain word for the kind.</summary>
public static class BtNames
{
    public const int MaxLength = 40;

    public static string Generic(BtKind kind) => kind switch
    {
        BtKind.Controller => "Controller",
        BtKind.Keyboard => "Keyboard",
        BtKind.Mouse => "Mouse",
        BtKind.Headphones => "Headphones",
        BtKind.Speaker => "Speaker",
        BtKind.Remote => "Remote",
        _ => "Bluetooth device",
    };

    /// <summary>The kind in words, as the list shows it.</summary>
    public static string KindWord(BtKind kind) => kind switch
    {
        BtKind.Controller => "controller",
        BtKind.Keyboard => "keyboard",
        BtKind.Mouse => "mouse",
        BtKind.Headphones => "headphones",
        BtKind.Speaker => "speaker",
        BtKind.Remote => "remote",
        _ => "other device",
    };

    /// <summary>The device's own name when it has a real one, cleaned up; null for empty or address-only names.</summary>
    public static string? RealName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || BtAddress.IsAddress(name))
        {
            return null;
        }

        var sb = new StringBuilder();
        foreach (var c in BtAddress.Scrub(name, string.Empty))
        {
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
        }

        var cleaned = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '-', '_', ':', '(', ')', '[', ']');
        if (cleaned.Length == 0 || BtAddress.IsAddress(cleaned))
        {
            return null;
        }

        return cleaned.Length <= MaxLength ? cleaned : cleaned[..MaxLength].TrimEnd();
    }

    public static bool HasRealName(string? name) => RealName(name) is not null;

    public static string Friendly(string? name, BtKind kind) => RealName(name) ?? Generic(kind);
}
