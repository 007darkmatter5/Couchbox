using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// A program a Retro Games piece needs on the box besides RetroArch (a standalone emulator such as Dolphin), as the piece's app.json names it (0.6.50).
/// Couchbox's helper installs it when the piece is installed or updated and removes it with the app; the piece's own code only starts it.
/// Kind "flatpak": <paramref name="Ref"/> ("app/ID/ARCH/BRANCH"), <paramref name="Remote"/> (flathub only) and the tested <paramref name="Commit"/>.
/// Kind "payload": one .tar.gz per architecture (<paramref name="Payloads"/>, the same block as a system app), unpacked to <see cref="AppsPaths.EmulatorDir"/>.
/// </summary>
public sealed record AppEmulator(
    string? Id,
    string? Kind,
    string? Name = null,
    string? Ref = null,
    string? AppId = null,
    string? Remote = null,
    string? Commit = null,
    long NeedBytes = 0,
    List<SystemPayload>? Payloads = null)
{
    public const string FlatpakKind = "flatpak";
    public const string PayloadKind = "payload";

    /// <summary>The most emulators one piece may name, and the most the install may take of the box (a runaway piece cannot fill the disk).</summary>
    public const int MaxPerPiece = 4;
    public const long MaxNeedBytes = 8L * 1024 * 1024 * 1024;

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);
    private static readonly Regex RefPattern = new(@"^app/([A-Za-z0-9._-]+)/([A-Za-z0-9_]+)/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex FileName = new(@"^[A-Za-z0-9._/-]{1,200}$", RegexOptions.CultureInvariant);

    /// <summary>The flatpak remote an emulator may come from. Only Flathub, the one the box already uses.</summary>
    public const string AllowedRemote = "flathub";

    public bool IsFlatpak => Kind == FlatpakKind;

    /// <summary>The architecture of a flatpak ref ("x86_64"), or null.</summary>
    public string? RefArch => Ref is not null && RefPattern.Match(Ref) is { Success: true } m ? m.Groups[2].Value : null;

    public SystemPayload? PayloadFor(string arch) => Payloads?.FirstOrDefault(p => p.Arch == arch);

    /// <summary>True when this emulator can be installed on this architecture.</summary>
    public bool SupportsArch(string arch) => IsFlatpak ? RefArch == arch : PayloadFor(arch) is not null;

    public bool IsValid(bool allowHttp = false)
    {
        if (Id is null || !IdPattern.IsMatch(Id) || NeedBytes < 0 || NeedBytes > MaxNeedBytes)
        {
            return false;
        }

        if (Kind == FlatpakKind)
        {
            return Ref is not null && RefPattern.Match(Ref) is { Success: true } m && AppId == m.Groups[1].Value
                && Remote == AllowedRemote && Commit is not null && Hex64.IsMatch(Commit);
        }

        if (Kind != PayloadKind || Payloads is not { Count: > 0 and <= 2 } payloads)
        {
            return false;
        }

        return payloads.All(p => p.Arch is "x86_64" or "aarch64"
            && p.Url is not null && Uri.TryCreate(p.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
            && uri.AbsolutePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
            && p.Size is > 0 and <= 4L * 1024 * 1024 * 1024 && p.Sha256 is not null && Hex64.IsMatch(p.Sha256)
            && (p.Prefix is null || FileName.IsMatch(p.Prefix))
            && p.Files is { Count: > 0 and <= 4000 } files
            && files.All(f => f.Name is not null && FileName.IsMatch(f.Name) && !f.Name.Split('/').Any(part => part is ".." or "." or "") && f.Sha256 is not null && Hex64.IsMatch(f.Sha256)));
    }
}

/// <summary>What the helper recorded about an emulator it installed for an app (installed.json), so removing the app takes it away.</summary>
public sealed record InstalledEmulator(string Id, string Kind, string? Ref = null, string? Commit = null);
