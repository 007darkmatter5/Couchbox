namespace Couchbox.Launcher.Themes;

public interface IThemeCatalog
{
    LauncherTheme Active { get; }

    IReadOnlyList<LauncherTheme> All { get; }

    LauncherTheme Get(string id);
}

/// <summary>
/// The list of looks. M3a registers the TV theme only.
/// M3c adds LCARS by registering another <see cref="LauncherTheme"/> here
/// and choosing it from Settings. No page changes.
/// </summary>
public sealed class ThemeCatalog : IThemeCatalog
{
    private readonly Dictionary<string, LauncherTheme> _themes;

    public ThemeCatalog()
    {
        var tv = TvTheme.Create();
        _themes = new Dictionary<string, LauncherTheme>(StringComparer.Ordinal)
        {
            [tv.Id] = tv,
        };
    }

    public LauncherTheme Active => _themes[TvTheme.Id];

    public IReadOnlyList<LauncherTheme> All => _themes.Values.ToList();

    public LauncherTheme Get(string id) =>
        _themes.TryGetValue(id, out var theme) ? theme : Active;
}
