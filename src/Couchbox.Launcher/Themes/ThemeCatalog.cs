namespace Couchbox.Launcher.Themes;

public interface IThemeCatalog
{
    LauncherTheme Active { get; }

    IReadOnlyList<LauncherTheme> All { get; }

    LauncherTheme Get(string id);

    void Select(string? id);
}

/// <summary>
/// The list of looks. M3a registers the TV theme only.
/// M3c adds LCARS by registering another <see cref="LauncherTheme"/> here
/// and choosing it from Settings. No page changes.
/// </summary>
public sealed class ThemeCatalog : IThemeCatalog
{
    private readonly LauncherTheme _tv = TvTheme.Create();
    private readonly LauncherTheme _lcars = LcarsTheme.Create();
    private string _active = TvTheme.Id;

    public LauncherTheme Active => Get(_active);

    public IReadOnlyList<LauncherTheme> All
    {
        get
        {
            var list = new List<LauncherTheme> { _tv, _lcars };
            foreach (var extra in ThemeRegistry.Snapshot())
            {
                if (list.All(theme => theme.Id != extra.Id))
                {
                    list.Add(extra);
                }
            }

            return list;
        }
    }

    public LauncherTheme Get(string id) =>
        All.FirstOrDefault(theme => theme.Id == id) ?? _tv;

    public void Select(string? id)
    {
        var theme = Get(id ?? "");
        _active = theme.Id;
    }
}
