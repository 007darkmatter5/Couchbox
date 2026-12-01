namespace Couchbox.Launcher.Focus;

/// <summary>
/// Two tiles on the home screen, Status and Settings. Back returns to the
/// tiles and leaves the highlight where it was. On the Settings screen the
/// arrows move a highlight between its two buttons and Select presses one.
/// </summary>
public sealed class LauncherNavigation
{
    public const string StatusId = "status";
    public const string SettingsId = "settings";

    public static readonly string[] Tiles = [StatusId, SettingsId];

    public const string CheckButtonId = "check";
    public const string UpdateButtonId = "update";

    /// <summary>The two buttons of the Updates section, top to bottom.</summary>
    public static readonly string[] SettingsButtons = [CheckButtonId, UpdateButtonId];

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    public int Index { get; private set; }

    public string FocusId => Tiles[Index];

    /// <summary>Which Settings button has the highlight. Only meaningful on the Settings screen.</summary>
    public int SettingsIndex { get; private set; }

    public string SettingsFocusId => SettingsButtons[SettingsIndex];

    /// <summary>Raised when Select is pressed on the Settings screen, with the focused button's id.</summary>
    public event Action<string>? SettingsActivated;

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

    public void FocusSettingsButton(int index)
    {
        SettingsIndex = Math.Clamp(index, 0, SettingsButtons.Length - 1);
        Changed?.Invoke();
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
        if (Screen == LauncherScreen.Settings && command != NavCommand.Back)
        {
            ApplyToSettings(command);
            Changed?.Invoke();
            return;
        }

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
                    SettingsIndex = 0;
                }

                break;
            case NavCommand.Back:
                Screen = LauncherScreen.Home;
                break;
        }

        Changed?.Invoke();
    }

    private void ApplyToSettings(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                SettingsIndex = Math.Max(0, SettingsIndex - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                SettingsIndex = Math.Min(SettingsButtons.Length - 1, SettingsIndex + 1);
                break;
            case NavCommand.Select:
                SettingsActivated?.Invoke(SettingsFocusId);
                break;
        }
    }
}
