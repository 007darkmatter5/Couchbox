namespace Couchbox.Launcher.Focus;

/// <summary>
/// Two tiles on the home screen, Status and Settings. Each opens an empty
/// page. Back returns to the tiles and leaves the highlight where it was.
/// </summary>
public sealed class LauncherNavigation
{
    public const string StatusId = "status";
    public const string SettingsId = "settings";

    public static readonly string[] Tiles = [StatusId, SettingsId];

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    public int Index { get; private set; }

    public string FocusId => Tiles[Index];

    /// <summary>Raised after Apply or FocusTile so views that read the highlight can re-render.</summary>
    public event Action? Changed;

    public void FocusTile(int index)
    {
        if (Screen == LauncherScreen.Home)
        {
            Index = Math.Clamp(index, 0, Tiles.Length - 1);
            Changed?.Invoke();
        }
    }

    public string Path => Screen switch
    {
        LauncherScreen.Status => "/status",
        LauncherScreen.Settings => "/settings",
        _ => "/",
    };

    public void SyncFromPath(string path)
    {
        Screen = path switch
        {
            "/status" => LauncherScreen.Status,
            "/settings" => LauncherScreen.Settings,
            _ => LauncherScreen.Home,
        };
    }

    public void Apply(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Max(0, Index - 1);
                }

                break;
            case NavCommand.Right:
            case NavCommand.Down:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Min(Tiles.Length - 1, Index + 1);
                }

                break;
            case NavCommand.Select:
                if (Screen == LauncherScreen.Home)
                {
                    Screen = FocusId == SettingsId ? LauncherScreen.Settings : LauncherScreen.Status;
                }

                break;
            case NavCommand.Back:
                Screen = LauncherScreen.Home;
                break;
        }

        Changed?.Invoke();
    }
}
