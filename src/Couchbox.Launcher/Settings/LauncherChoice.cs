namespace Couchbox.Launcher.Settings;

/// <summary>
/// Which home screen opens. Stored on the data partition so an update or a
/// rollback leaves the choice where it is. A missing file means the new launcher.
/// </summary>
public sealed class LauncherChoice
{
    public const string Blazor = "blazor";
    public const string Classic = "classic";
    public const string DefaultPath = "/var/lib/couchbox/launcher";

    private readonly string _path;

    public LauncherChoice()
        : this(DefaultPath)
    {
    }

    public LauncherChoice(string path) => _path = path;

    public string Read()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return Blazor;
            }

            var text = File.ReadAllText(_path).Trim();
            return text == Classic ? Classic : Blazor;
        }
        catch (IOException)
        {
            return Blazor;
        }
        catch (UnauthorizedAccessException)
        {
            return Blazor;
        }
    }

    public void Write(string? mode)
    {
        var value = mode == Classic ? Classic : Blazor;
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_path, value + "\n");
    }
}
