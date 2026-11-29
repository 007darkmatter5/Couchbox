namespace Couchbox.Launcher.Themes;

/// <summary>
/// Extra looks registered by a theme package. The tile pages do not change.
/// </summary>
public static class ThemeRegistry
{
    private static readonly List<LauncherTheme> Extra = [];

    public static void Register(LauncherTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        lock (Extra)
        {
            Extra.RemoveAll(item => item.Id == theme.Id);
            Extra.Add(theme);
        }
    }

    public static IReadOnlyList<LauncherTheme> Snapshot()
    {
        lock (Extra)
        {
            return Extra.ToList();
        }
    }
}
