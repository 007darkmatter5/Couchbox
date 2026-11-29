namespace Couchbox.Launcher.Settings;

/// <summary>
/// Which look is on screen. Stored on the data partition so a reboot or an
/// update leaves it in place. A missing file means the TV theme.
/// </summary>
public sealed class ThemeChoice
{
    public const string DefaultPath = "/var/lib/couchbox/theme";

    private readonly string _path;

    public ThemeChoice()
        : this(DefaultPath)
    {
    }

    public ThemeChoice(string path) => _path = path;

    public string Read()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return "";
            }

            return File.ReadAllText(_path).Trim().ToLowerInvariant();
        }
        catch (IOException)
        {
            return "";
        }
        catch (UnauthorizedAccessException)
        {
            return "";
        }
    }

    public void Write(string? id)
    {
        var value = (id ?? "").Trim().ToLowerInvariant();
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_path, value + "\n");
    }
}
