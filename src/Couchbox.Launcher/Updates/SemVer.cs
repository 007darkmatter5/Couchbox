namespace Couchbox.Launcher.Updates;

/// <summary>
/// Plain MAJOR.MINOR.PATCH. Pre-release suffixes and build metadata are not
/// versions here: a tag such as v1.2.3-rc1 is simply not a release.
/// </summary>
public readonly record struct SemVer(int Major, int Minor, int Patch) : IComparable<SemVer>
{
    public static SemVer Zero => new(0, 0, 0);

    public static bool TryParse(string? text, out SemVer version)
    {
        version = default;
        if (text is null)
        {
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length != 3 || !TryPart(parts[0], out var major) || !TryPart(parts[1], out var minor)
            || !TryPart(parts[2], out var patch))
        {
            return false;
        }

        version = new SemVer(major, minor, patch);
        return true;
    }

    /// <summary>Only a plain tag vX.Y.Z.</summary>
    public static bool TryParseTag(string? tag, out SemVer version)
    {
        version = default;
        return tag is not null && tag.Length > 1 && tag[0] == 'v' && TryParse(tag[1..], out version);
    }

    private static bool TryPart(string text, out int value)
    {
        value = 0;
        if (text.Length is 0 or > 6 || (text.Length > 1 && text[0] == '0'))
        {
            return false;
        }

        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }

            value = value * 10 + (c - '0');
        }

        return true;
    }

    public int CompareTo(SemVer other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;

    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;

    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;

    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
