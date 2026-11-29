namespace Couchbox.Launcher.Settings;

/// <summary>
/// lite when couchbox-render-mode says the box has no real GPU.
/// </summary>
public static class RenderPace
{
    public const string Path = "/run/couchbox/render-mode";

    public static bool Lite(string? path = null)
    {
        try
        {
            var file = path ?? Path;
            if (!File.Exists(file))
            {
                return false;
            }

            return File.ReadAllText(file).Trim().Equals("lite", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
