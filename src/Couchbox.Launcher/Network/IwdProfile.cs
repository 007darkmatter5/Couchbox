using System.Text;

namespace Couchbox.Launcher.Network;

/// <summary>iwd keeps one small file per saved Wi-Fi network in its state directory.</summary>
public static class IwdProfile
{
    public const int MinPassword = 8;
    public const int MaxPassword = 63;

    public static readonly string[] Extensions = [".psk", ".open", ".8021x"];

    /// <summary>
    /// iwd names the file after the network. Letters, digits, space, '-' and '_' are used as they are;
    /// anything else is the SSID's bytes in hex behind an '='.
    /// </summary>
    public static string FileName(string ssid, string extension)
    {
        var plain = ssid.Length > 0 && ssid.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' or '-' or '_');
        return plain
            ? ssid + extension
            : "=" + Convert.ToHexString(Encoding.UTF8.GetBytes(ssid)).ToLowerInvariant() + extension;
    }

    public static bool ValidSsid(string? ssid) =>
        !string.IsNullOrEmpty(ssid)
        && Encoding.UTF8.GetByteCount(ssid) <= 32
        && !ssid.Any(char.IsControl);

    /// <summary>A WPA passphrase is 8 to 63 printable ASCII characters.</summary>
    public static bool ValidPassword(string? password) =>
        password is not null
        && password.Length is >= MinPassword and <= MaxPassword
        && password.All(c => c is >= ' ' and <= '~');

    public static string PskFile(string password) => "[Security]\nPassphrase=" + password + "\n";
}
