using System.Text;
using Tmds.DBus.Protocol;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// What a failed BlueZ call looks like in the journal: the D-Bus error name and message, on one line, with
/// addresses hidden. Only BlueZ's own error text is ever used (it never carries a code or a PIN); anything else
/// is logged by type name only.
/// </summary>
public static class BtLogText
{
    public const int MaxMessage = 200;

    /// <summary>"org.bluez.Error.AuthenticationFailed: Authentication Failed" for a D-Bus error, else the exception type name.</summary>
    public static string Describe(Exception e) =>
        e is DBusErrorReplyException d ? Error(d.ErrorName, d.ErrorMessage) : e.GetType().Name;

    public static string Error(string? name, string? message)
    {
        var n = Clean(name, 100);
        var m = Clean(message, MaxMessage);
        return n.Length == 0 ? (m.Length == 0 ? "unknown" : m) : m.Length == 0 ? n : n + ": " + m;
    }

    /// <summary>Single line: control and odd whitespace characters become spaces, runs of spaces collapse, addresses are hidden, capped.</summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(char.IsControl(c) || char.IsWhiteSpace(c) || char.IsSurrogate(c) ? ' ' : c);
        }

        var line = string.Join(' ', BtAddress.Scrub(sb.ToString()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return line.Length > max ? line[..max].TrimEnd() : line;
    }
}
